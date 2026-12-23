using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Custodia.Domain.Common;
using Fluid;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Custodia.Infrastructure.Reporting;

/// <summary>The YAML a customer writes. See docs/reports.md.</summary>
public sealed class ReportDefinition
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Dataset { get; set; } = "";
    public List<ReportColumn> Columns { get; set; } = [];
    public List<ReportFilter> Filters { get; set; } = [];
    public List<ReportParameter> Parameters { get; set; } = [];
    public List<ReportSort> Sort { get; set; } = [];
    public string? GroupBy { get; set; }
}

public sealed class ReportColumn { public string Field { get; set; } = ""; public string? Label { get; set; } }
public sealed class ReportFilter
{
    public string Field { get; set; } = "";
    public string Op { get; set; } = "eq";
    public string? Value { get; set; }
    public List<string>? Values { get; set; }
    /// <summary>Takes the value from a parameter instead. A blank optional parameter skips the filter.</summary>
    public string? Parameter { get; set; }
}
public sealed class ReportParameter
{
    public string Name { get; set; } = "";
    public string? Label { get; set; }
    public string Type { get; set; } = "text";
    public string? Default { get; set; }
    public bool Required { get; set; }
}
public sealed class ReportSort { public string Field { get; set; } = ""; public bool Descending { get; set; } }

/// <summary>A report as found on disk. Definition is null when it cannot be used; Problems says why.</summary>
public sealed record ReportSource(string Slug, bool IsBuiltIn, string ContentHash, ReportDefinition? Definition, string? Template,
    IReadOnlyList<string> Problems);

public static partial class ReportParser
{
    public const int MaxDefinitionBytes = 64 * 1024, MaxTemplateBytes = 256 * 1024;
    public static readonly string[] ParameterTypes = ["text", "number", "date"];
    public static readonly FluidParser Liquid = new();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,59}$")]
    private static partial Regex SlugPattern();
    public static bool IsSlug(string text) => SlugPattern().IsMatch(text);

    public static ReportSource Parse(string slug, bool builtIn, string yaml, string? template, IReadOnlyCollection<ReportDataset> datasets)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{yaml}\0{template}")));
        var problems = new List<string>();
        ReportDefinition? definition = null;
        try
        {
            // Unknown keys are errors, so a misspelt "filters" cannot quietly produce an unfiltered report.
            definition = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).WithDuplicateKeyChecking()
                .Build().Deserialize<ReportDefinition>(yaml);
            if (definition is null) problems.Add("report.yaml is empty.");
            else Validate(definition, datasets, problems);
        }
        catch (YamlException e) { problems.Add($"report.yaml line {e.Start.Line}: {(e.InnerException ?? e).Message}"); }
        if (template is not null && !Liquid.TryParse(template, out _, out var error)) problems.Add($"template.liquid: {error}");
        return new(slug, builtIn, hash, problems.Count == 0 ? definition : null, template, problems);
    }

    private static void Validate(ReportDefinition d, IReadOnlyCollection<ReportDataset> datasets, List<string> problems)
    {
        // YAML can set a list to null explicitly.
        (d.Columns, d.Filters, d.Parameters, d.Sort) = (d.Columns ?? [], d.Filters ?? [], d.Parameters ?? [], d.Sort ?? []);
        if (string.IsNullOrWhiteSpace(d.Name)) problems.Add("name is required.");
        if (datasets.FirstOrDefault(s => s.Name == d.Dataset) is not { } dataset)
        {
            problems.Add($"dataset must be one of: {string.Join(", ", datasets.Select(s => s.Name))}.");
            return;
        }
        if (d.Columns.Count is 0 or > 60) problems.Add("columns must list between 1 and 60 fields.");
        foreach (var column in d.Columns) CheckField(column?.Field, "columns");
        foreach (var sort in d.Sort) CheckField(sort?.Field, "sort", custom: false);
        if (d.GroupBy is not null) CheckField(d.GroupBy, "groupBy", custom: false);

        foreach (var p in d.Parameters)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) problems.Add("Every parameter needs a name.");
            if (!ParameterTypes.Contains(p.Type)) problems.Add($"Parameter '{p.Name}': type must be one of: {string.Join(", ", ParameterTypes)}.");
        }
        if (d.Parameters.GroupBy(p => p.Name).Any(g => g.Count() > 1)) problems.Add("Two parameters have the same name.");

        foreach (var f in d.Filters)
        {
            if (CheckField(f.Field, "filters") is not { } type) continue;
            if (!FilterOperators.For(type).Contains(f.Op))
                problems.Add($"Filter on '{f.Field}': op must be one of: {string.Join(", ", FilterOperators.For(type))}.");
            var given = new[] { f.Value is not null, f.Values is { Count: > 0 }, f.Parameter is not null }.Count(x => x);
            if (f.Op is "empty" or "notEmpty" ? given != 0 : given != 1)
                problems.Add($"Filter on '{f.Field}': give exactly one of value, values or parameter (none for empty and notEmpty).");
            if (f.Values is not null && f.Op != "in") problems.Add($"Filter on '{f.Field}': values needs op: in.");
            if (f.Parameter is not null && d.Parameters.TrueForAll(p => p.Name != f.Parameter))
                problems.Add($"Filter on '{f.Field}': there is no parameter named '{f.Parameter}'.");
            if (f.Value is not null)
                try { ReportValues.Parse(f.Value, type, f.Field, DateOnly.MinValue.AddYears(2000)); }
                catch (DomainException e) { problems.Add(e.Message); }
        }

        FieldType? CheckField(string? field, string where, bool custom = true)
        {
            if (field is not null && field.StartsWith(ReportDataset.CustomPrefix, StringComparison.Ordinal))
            {
                if (dataset.SupportsCustomFields && custom && field.Length > ReportDataset.CustomPrefix.Length) return FieldType.Text;
                problems.Add($"{where}: '{field}' cannot be used here.");
                return null;
            }
            if (dataset.Fields.FirstOrDefault(x => x.Name == field) is { } found) return found.Type;
            problems.Add($"{where}: dataset '{dataset.Name}' has no field '{field}'.");
            return null;
        }
    }
}
