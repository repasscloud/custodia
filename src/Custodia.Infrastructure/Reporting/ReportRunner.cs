using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using ClosedXML.Excel;
using Custodia.Contracts;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Importing;
using Custodia.Infrastructure.Persistence;
using Fluid;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Reporting;

public sealed record ReportLimits(int MaxRows, TimeSpan Timeout);
public sealed record ReportRow(string? Group, object?[] Cells);
public sealed record ReportOutput(ReportDefinition Definition, string Organisation, DateTimeOffset GeneratedAt, IReadOnlyList<ReportColumnDto> Columns,
    List<ReportRow> Rows, bool Truncated, IReadOnlyDictionary<string, string?> Parameters);

public sealed class ReportRunner(CustodiaDbContext db, ReportLibrary library, ReportLimits limits, TimeProvider clock, OrganisationCalendar calendar)
{
    public async Task<ReportOutput> RunAsync(ReportDefinition definition, IReadOnlyDictionary<string, string?> supplied, ReportViewer viewer, CancellationToken ct)
    {
        var dataset = library.Datasets.Single(d => d.Name == definition.Dataset);
        if (dataset.Permission is { } needed && !viewer.Permissions.Contains(needed))
            throw new DomainException("You do not have permission to see the data in this report.");
        if (viewer.Scope.DepartmentIds is not null && !dataset.SupportsDepartmentScope)
            throw new DomainException("This report covers the whole organisation, so it is not available to department users.");

        var today = calendar.Today;
        var parameters = Resolve(definition, supplied, today);
        var filters = new List<ActiveFilter>();
        foreach (var f in definition.Filters)
        {
            var field = Field(dataset, f.Field);
            var values = f.Parameter is { } p ? parameters[p] is { } text ? [text] : [] : f.Values ?? (f.Value is null ? [] : [f.Value]);
            if (values.Count == 0 && f.Op is not ("empty" or "notEmpty")) continue; // optional parameter left blank
            filters.Add(new(field, f.Op, values.Select(v => ReportValues.Parse(v, field.Type, f.Field, today))
                .Select(v => v is DateTimeOffset t ? calendar.StartOf(DateOnly.FromDateTime(t.DateTime)) : v).ToList()));
        }
        // Grouping sorts by the group first, so each group appears once.
        List<ReportSort> sort = [.. definition.GroupBy is { } g ? [new ReportSort { Field = g }] : Array.Empty<ReportSort>(), .. definition.Sort];
        if (sort.Count == 0) sort.Add(new ReportSort { Field = dataset.Fields[0].Name });

        // One extra row reveals that the limit cut something off.
        var rows = await dataset.LoadAsync(db, viewer, filters, sort, limits.MaxRows + 1, ct);
        // Times are shown on the customer's clock, not in UTC.
        foreach (var row in rows)
            foreach (var (key, value) in row) if (value is DateTimeOffset time) row[key] = calendar.ToLocal(time);
        var truncated = rows.Count > limits.MaxRows;
        if (truncated) rows.RemoveAt(rows.Count - 1);

        var columns = definition.Columns.Select(c => new ReportColumnDto(c.Field, c.Label ?? Label(c.Field), Field(dataset, c.Field).Type.ToString())).ToList();
        var output = rows.ConvertAll(r => new ReportRow(
            definition.GroupBy is { } by ? Display(r[by]) ?? "(none)" : null,
            columns.Select(c => r.GetValueOrDefault(Key(c.Field))).ToArray()));
        var organisation = await db.Organisations.Where(o => o.Id == viewer.Scope.OrganisationId).Select(o => o.Name).SingleAsync(ct);
        return new(definition, organisation, calendar.ToLocal(clock.GetUtcNow()), columns, output, truncated, parameters);
    }

    private static Dictionary<string, string?> Resolve(ReportDefinition definition, IReadOnlyDictionary<string, string?> supplied, DateOnly today)
    {
        if (supplied.Keys.FirstOrDefault(k => definition.Parameters.TrueForAll(p => p.Name != k)) is { } unknown)
            throw new DomainException($"This report has no parameter named '{unknown}'.", unknown);
        return definition.Parameters.ToDictionary(p => p.Name, p =>
        {
            var value = supplied.TryGetValue(p.Name, out var given) && !string.IsNullOrWhiteSpace(given) ? given.Trim() : p.Default;
            if (value is null) return p.Required ? throw new DomainException($"{p.Label ?? p.Name} is required.", p.Name) : null;
            var type = p.Type switch { "date" => FieldType.Date, "number" => FieldType.Number, _ => FieldType.Text };
            // Relative dates become real ones, so the printed report shows the date that was used.
            return Display(ReportValues.Parse(value, type, p.Label ?? p.Name, today));
        });
    }

    private static ReportField Field(ReportDataset dataset, string name) =>
        dataset.Fields.FirstOrDefault(f => f.Name == name) ?? new ReportField(name, FieldType.Text);

    // Custom field names match without regard to case.
    private static string Key(string field) => field.StartsWith(ReportDataset.CustomPrefix, StringComparison.Ordinal)
        ? ReportDataset.CustomPrefix + field[ReportDataset.CustomPrefix.Length..].ToUpperInvariant() : field;

    private static string Label(string field)
    {
        if (field.StartsWith(ReportDataset.CustomPrefix, StringComparison.Ordinal)) return field[ReportDataset.CustomPrefix.Length..];
        var words = string.Concat(field.Select(c => char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString()));
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    public static string? Display(object? value) => value switch
    {
        null => null,
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.00##", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };
}

public static class ReportRenderer
{
    public static ReportData Json(ReportOutput o) => new(o.Definition.Name, o.GeneratedAt, o.Columns,
        o.Rows.ConvertAll(r => (IReadOnlyList<string?>)r.Cells.Select(ReportRunner.Display).ToList()), o.Truncated);

    public static byte[] Csv(ReportOutput o)
    {
        static string Quote(string? value) => $"\"{SpreadsheetSafety.Csv(value).Replace("\"", "\"\"")}\"";
        var text = new StringBuilder().AppendJoin(',', o.Columns.Select(c => Quote(c.Label))).Append("\r\n");
        foreach (var row in o.Rows) text.AppendJoin(',', row.Cells.Select(c => Quote(ReportRunner.Display(c)))).Append("\r\n");
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    public static byte[] Xlsx(ReportOutput o)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Report");
        for (var c = 0; c < o.Columns.Count; c++) sheet.Cell(1, c + 1).SetValue(o.Columns[c].Label).Style.Font.SetBold();
        for (var r = 0; r < o.Rows.Count; r++)
            for (var c = 0; c < o.Columns.Count; c++)
            {
                var cell = sheet.Cell(r + 2, c + 1);
                // Typed cells sort and total properly. SetValue stores text as text, so "=..." is never a formula.
                switch (o.Rows[r].Cells[c])
                {
                    case null: break;
                    case DateOnly d: cell.SetValue(d.ToDateTime(TimeOnly.MinValue)).Style.DateFormat.SetFormat("yyyy-mm-dd"); break;
                    case DateTimeOffset t: cell.SetValue(t.DateTime).Style.DateFormat.SetFormat("yyyy-mm-dd hh:mm"); break;
                    case decimal m: cell.SetValue(m); break;
                    case int i: cell.SetValue(i); break;
                    case var other: cell.SetValue(ReportRunner.Display(other)); break;
                }
            }
        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, o.Rows.Count + 1, o.Columns.Count).SetAutoFilter();
        for (var c = 1; c <= o.Columns.Count; c++) sheet.Column(c).Width = 20;
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    public static async Task<string> HtmlAsync(ReportOutput o, string? template, CancellationToken ct)
    {
        if (!ReportParser.Liquid.TryParse(template ?? DefaultTemplate, out var liquid, out var error)) throw new DomainException($"template.liquid: {error}");
        // Templates see plain text values only: no .NET objects, files or includes.
        var rows = o.Rows.ConvertAll(r => (r.Group, Cells: o.Columns.Select((c, i) => (c.Field, Text: ReportRunner.Display(r.Cells[i]) ?? "")).ToList()));
        static Dictionary<string, object> Row(List<(string Field, string Text)> cells)
        {
            var row = new Dictionary<string, object> { ["cells"] = cells.Select(c => c.Text).ToList() };
            foreach (var (field, text) in cells) row[field.Replace("custom:", "")] = text;
            return row;
        }
        var options = new TemplateOptions { MaxSteps = 2_000_000, MaxRecursion = 50 };
        var context = new TemplateContext(options);
        context.SetValue("report", new Dictionary<string, object>
        {
            ["name"] = o.Definition.Name, ["description"] = o.Definition.Description ?? "", ["organisation"] = o.Organisation,
            ["generatedAt"] = ReportRunner.Display(o.GeneratedAt)!, ["truncated"] = o.Truncated, ["count"] = o.Rows.Count,
        });
        context.SetValue("parameters", o.Definition.Parameters.Where(p => o.Parameters[p.Name] is not null)
            .Select(p => new Dictionary<string, object> { ["label"] = p.Label ?? p.Name, ["value"] = o.Parameters[p.Name]! }).ToList());
        context.SetValue("columns", o.Columns.Select(c => c.Label).ToList());
        context.SetValue("rows", rows.ConvertAll(r => Row(r.Cells)));
        context.SetValue("groups", rows.GroupBy(r => r.Group).Select(g => new Dictionary<string, object>
        {
            ["name"] = g.Key ?? "", ["count"] = g.Count(), ["rows"] = g.Select(r => Row(r.Cells)).ToList(),
        }).ToList());
        try
        {
            // The encoder escapes every value, so asset names cannot inject HTML. WaitAsync bounds slow templates.
            return await Task.Run(() => liquid.RenderAsync(context, HtmlEncoder.Default).AsTask(), ct).WaitAsync(ct);
        }
        catch (InvalidOperationException) { throw new DomainException("The template did too much work and was stopped."); }
    }

    private const string DefaultTemplate = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><title>{{ report.name }}</title>
        <style>
          @page { size: A4 landscape; margin: 14mm }
          body { font: 13px/1.45 system-ui, sans-serif; color: #1b2430; margin: 24px }
          h1 { font-size: 22px; margin: 0 } h2 { font-size: 15px; margin: 22px 0 6px }
          .meta { color: #5a6675; margin: 4px 0 18px }
          table { border-collapse: collapse; width: 100% } thead { display: table-header-group } tr { break-inside: avoid }
          th { text-align: left; border-bottom: 2px solid #1b2430; padding: 5px 8px } td { border-bottom: 1px solid #dde2e8; padding: 5px 8px; vertical-align: top }
          .warn { background: #fff3d6; padding: 8px 12px }
        </style></head><body>
        <h1>{{ report.name }}</h1>
        <p class="meta">{{ report.organisation }} · {{ report.count }} rows · {{ report.generatedAt }}{% for p in parameters %} · {{ p.label }}: {{ p.value }}{% endfor %}</p>
        {% if report.truncated %}<p class="warn">This report reached the row limit, so some rows are missing.</p>{% endif %}
        {% for g in groups %}
        {% if g.name != "" %}<h2>{{ g.name }} ({{ g.count }})</h2>{% endif %}
        <table><thead><tr>{% for c in columns %}<th>{{ c }}</th>{% endfor %}</tr></thead>
        <tbody>{% for r in g.rows %}<tr>{% for v in r.cells %}<td>{{ v }}</td>{% endfor %}</tr>{% endfor %}</tbody></table>
        {% endfor %}
        {% if report.count == 0 %}<p>Nothing matches this report.</p>{% endif %}
        </body></html>
        """;
}
