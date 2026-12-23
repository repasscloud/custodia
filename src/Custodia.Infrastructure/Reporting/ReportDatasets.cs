using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Reporting;

public enum FieldType { Text, Number, Date, DateTime }
public sealed record ReportField(string Name, FieldType Type);
public sealed record ActiveFilter(ReportField Field, string Op, IReadOnlyList<object> Values);

public static class FilterOperators
{
    private static readonly string[] Text = ["eq", "ne", "contains", "in", "empty", "notEmpty"];
    private static readonly string[] Ordered = ["eq", "ne", "lt", "lte", "gt", "gte", "empty", "notEmpty"];
    public static string[] For(FieldType type) => type == FieldType.Text ? Text : Ordered;
}

public static class ReportValues
{
    /// <summary>Dates may be relative, such as "today" or "today+90", so a saved report stays current.</summary>
    public static object Parse(string text, FieldType type, string field, DateOnly today)
    {
        text = text.Trim();
        switch (type)
        {
            case FieldType.Text: return text;
            case FieldType.Number:
                return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    ? number : throw new DomainException($"'{field}' needs a number, not '{text}'.", field);
            default:
                DateOnly date;
                if (text.StartsWith("today", StringComparison.OrdinalIgnoreCase))
                {
                    var offset = text[5..].Replace(" ", "");
                    if (offset.Length == 0) date = today;
                    else if (offset[0] is '+' or '-' && int.TryParse(offset, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var days) && Math.Abs(days) <= 36500)
                        date = today.AddDays(days);
                    else throw Bad();
                }
                else if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", out date)) throw Bad();
                return type == FieldType.Date ? date : new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }
        DomainException Bad() => new($"'{field}' needs a date such as 2026-12-31 or today+90, not '{text}'.", field);
    }
}

/// <summary>Who is running the report. Datasets must apply it before anything else.</summary>
public sealed record ReportViewer(AssetScope Scope, IReadOnlyCollection<string> Permissions);

/// <summary>
/// An approved source of rows. Reports can only name one of these and its fields, never a table or SQL, so
/// they cannot reach passwords, sessions or another department's assets.
/// </summary>
public abstract class ReportDataset
{
    public const string CustomPrefix = "custom:";
    public abstract string Name { get; }
    public abstract IReadOnlyList<ReportField> Fields { get; }
    /// <summary>Needed as well as permission to run reports.</summary>
    public virtual string? Permission => null;
    /// <summary>False when rows cannot be limited to a department, so department-scoped users are refused.</summary>
    public virtual bool SupportsDepartmentScope => true;
    public virtual bool SupportsCustomFields => false;

    public abstract Task<List<Dictionary<string, object?>>> LoadAsync(CustodiaDbContext db, ReportViewer viewer, IReadOnlyList<ActiveFilter> filters,
        IReadOnlyList<ReportSort> sort, int limit, CancellationToken ct);
}

public abstract class ReportDataset<TRow> : ReportDataset where TRow : class
{
    private static readonly Dictionary<string, PropertyInfo> Properties = typeof(TRow).GetProperties()
        .Where(p => p.GetCustomAttribute<HiddenAttribute>() is null).ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));

    public override IReadOnlyList<ReportField> Fields { get; } = Properties.Select(p => new ReportField(p.Key, TypeOf(p.Value.PropertyType))).ToList();

    protected abstract IQueryable<TRow> Query(CustodiaDbContext db, ReportViewer viewer);

    protected virtual IQueryable<TRow> FilterCustom(CustodiaDbContext db, IQueryable<TRow> rows, string field, ActiveFilter filter) => rows;
    protected virtual Task AddCustomAsync(CustodiaDbContext db, List<TRow> rows, List<Dictionary<string, object?>> output, CancellationToken ct) => Task.CompletedTask;

    public override async Task<List<Dictionary<string, object?>>> LoadAsync(CustodiaDbContext db, ReportViewer viewer,
        IReadOnlyList<ActiveFilter> filters, IReadOnlyList<ReportSort> sort, int limit, CancellationToken ct)
    {
        var rows = Query(db, viewer);
        foreach (var filter in filters)
            rows = filter.Field.Name.StartsWith(CustomPrefix, StringComparison.Ordinal)
                ? FilterCustom(db, rows, filter.Field.Name[CustomPrefix.Length..], filter)
                : rows.Where(Predicate(filter));
        var found = await Order(rows, sort).Take(limit).ToListAsync(ct);
        var output = found.ConvertAll(r => Properties.ToDictionary(p => p.Key, p => p.Value.GetValue(r)));
        if (SupportsCustomFields) await AddCustomAsync(db, found, output, ct);
        return output;
    }

    private static IQueryable<TRow> Order(IQueryable<TRow> rows, IReadOnlyList<ReportSort> sort)
    {
        var expression = rows.Expression;
        for (var i = 0; i < sort.Count; i++)
        {
            var row = Expression.Parameter(typeof(TRow));
            var key = Expression.Lambda(Expression.Property(row, Properties[sort[i].Field]), row);
            var method = (i == 0 ? "OrderBy" : "ThenBy") + (sort[i].Descending ? "Descending" : "");
            expression = Expression.Call(typeof(Queryable), method, [typeof(TRow), key.ReturnType], expression, Expression.Quote(key));
        }
        return rows.Provider.CreateQuery<TRow>(expression);
    }

    private static Expression<Func<TRow, bool>> Predicate(ActiveFilter filter)
    {
        var row = Expression.Parameter(typeof(TRow));
        var member = Expression.Property(row, Properties[filter.Field.Name]);
        var isNull = Nullable.GetUnderlyingType(member.Type) is null && member.Type.IsValueType
            ? (Expression)Expression.Constant(false) : Expression.Equal(member, Expression.Constant(null, member.Type));
        if (filter.Field.Type == FieldType.Text && filter.Op is "empty") isNull = Expression.OrElse(isNull, Expression.Equal(member, Expression.Constant("")));
        Expression body = filter.Op switch
        {
            "empty" => isNull,
            "notEmpty" => Expression.Not(isNull),
            "in" => filter.Values.Select(v => Compare(member, "eq", v)).Aggregate(Expression.OrElse),
            // "Not X" should include blanks, which plain SQL comparison would silently drop.
            "ne" => Expression.OrElse(isNull, Compare(member, "ne", filter.Values[0])),
            _ => Compare(member, filter.Op, filter.Values[0]),
        };
        return Expression.Lambda<Func<TRow, bool>>(body, row);
    }

    private sealed class Box<T>(T value) { public T Value { get; } = value; }

    private static Expression Compare(MemberExpression member, string op, object value)
    {
        if (member.Type == typeof(string))
        {
            // Upper-cased on both sides so results do not depend on the database's collation.
            var upper = Expression.Call(member, typeof(string).GetMethod(nameof(string.ToUpper), Type.EmptyTypes)!);
            var text = Parameter(((string)value).ToUpperInvariant(), typeof(string));
            var matches = op == "contains"
                ? (Expression)Expression.Call(upper, typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!, text)
                : Expression.MakeBinary(op == "ne" ? ExpressionType.NotEqual : ExpressionType.Equal, upper, text);
            return Expression.AndAlso(Expression.NotEqual(member, Expression.Constant(null, typeof(string))), matches);
        }
        var target = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        var converted = value is IConvertible ? Convert.ChangeType(value, target, CultureInfo.InvariantCulture) : value;
        var kind = op switch
        {
            "eq" => ExpressionType.Equal, "ne" => ExpressionType.NotEqual, "lt" => ExpressionType.LessThan, "lte" => ExpressionType.LessThanOrEqual,
            "gt" => ExpressionType.GreaterThan, "gte" => ExpressionType.GreaterThanOrEqual, _ => throw new InvalidOperationException(op),
        };
        return Expression.MakeBinary(kind, member, Expression.Convert(Parameter(converted, target), member.Type));
    }

    /// <summary>Reads the value from an object so EF sends it as a query parameter, never as SQL text.</summary>
    private static MemberExpression Parameter(object value, Type type) =>
        Expression.Property(Expression.Constant(Activator.CreateInstance(typeof(Box<>).MakeGenericType(typeof(TRow), type), value)), "Value");

    private static FieldType TypeOf(Type type) => Type.GetTypeCode(Nullable.GetUnderlyingType(type) ?? type) switch
    {
        TypeCode.String => FieldType.Text,
        TypeCode.Decimal or TypeCode.Int32 => FieldType.Number,
        _ when (Nullable.GetUnderlyingType(type) ?? type) == typeof(DateOnly) => FieldType.Date,
        _ when (Nullable.GetUnderlyingType(type) ?? type) == typeof(DateTimeOffset) => FieldType.DateTime,
        _ => throw new InvalidOperationException($"Report rows cannot expose {type}."),
    };
}

/// <summary>Needed to build the row but not offered to report authors.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HiddenAttribute : Attribute;

public sealed class AssetReportRow
{
    [Hidden] public Guid Id { get; init; }
    public string Tag { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Category { get; init; }
    public string? Status { get; init; }
    public string? Condition { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
    public string? SerialNumber { get; init; }
    public string? Location { get; init; }
    public string? Department { get; init; }
    public string? Custodian { get; init; }
    public string? CustodianEmail { get; init; }
    public string? Supplier { get; init; }
    public DateOnly? PurchaseDate { get; init; }
    public decimal? PurchasePrice { get; init; }
    public string? Currency { get; init; }
    public DateOnly? WarrantyExpiry { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed class AssetDataset : ReportDataset<AssetReportRow>
{
    public override string Name => "assets";
    public override string Permission => Permissions.AssetsRead;
    public override bool SupportsCustomFields => true;

    protected override IQueryable<AssetReportRow> Query(CustodiaDbContext db, ReportViewer viewer) =>
        viewer.Scope.Apply(db.Assets.AsNoTracking()).Where(a => a.ArchivedAt == null).Select(a => new AssetReportRow
        {
            Id = a.Id, Tag = a.Tag, Name = a.Name, Condition = (string)(object)a.Condition, Manufacturer = a.Manufacturer, Model = a.Model,
            SerialNumber = a.SerialNumber, PurchaseDate = a.PurchaseDate, PurchasePrice = a.PurchasePrice, Currency = a.Currency,
            WarrantyExpiry = a.WarrantyExpiry, CreatedAt = a.CreatedAt, UpdatedAt = a.UpdatedAt,
            Category = db.AssetCategories.Where(c => c.Id == a.CategoryId).Select(c => c.Name).FirstOrDefault(),
            Status = db.AssetStatuses.Where(s => s.Id == a.StatusId).Select(s => s.Name).FirstOrDefault(),
            Location = db.Locations.Where(l => l.Id == a.LocationId).Select(l => l.Name).FirstOrDefault(),
            Department = db.Departments.Where(d => d.Id == a.DepartmentId).Select(d => d.Name).FirstOrDefault(),
            Custodian = db.People.Where(p => p.Id == a.CustodianId).Select(p => p.Name).FirstOrDefault(),
            CustodianEmail = db.People.Where(p => p.Id == a.CustodianId).Select(p => p.Email).FirstOrDefault(),
            Supplier = db.Suppliers.Where(s => s.Id == a.SupplierId).Select(s => s.Name).FirstOrDefault(),
        });

    protected override IQueryable<AssetReportRow> FilterCustom(CustodiaDbContext db, IQueryable<AssetReportRow> rows, string field, ActiveFilter filter)
    {
        var name = field.ToUpperInvariant();
        var values = from v in db.CustomFieldValues join f in db.CustomFields on v.FieldId equals f.Id
                     where f.Name.ToUpper() == name && f.IsActive select v;
        var wanted = filter.Values.Select(v => ((string)v).ToUpperInvariant()).ToList();
        var first = wanted.FirstOrDefault() ?? "";
        return filter.Op switch
        {
            "empty" => rows.Where(r => !values.Any(v => v.AssetId == r.Id)),
            "notEmpty" => rows.Where(r => values.Any(v => v.AssetId == r.Id)),
            "contains" => rows.Where(r => values.Any(v => v.AssetId == r.Id && v.Display.ToUpper().Contains(first))),
            "ne" => rows.Where(r => !values.Any(v => v.AssetId == r.Id && v.Display.ToUpper() == first)),
            _ => rows.Where(r => values.Any(v => v.AssetId == r.Id && wanted.Contains(v.Display.ToUpper()))),
        };
    }

    protected override async Task AddCustomAsync(CustodiaDbContext db, List<AssetReportRow> rows, List<Dictionary<string, object?>> output, CancellationToken ct)
    {
        var index = rows.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i);
        foreach (var chunk in rows.Select(r => r.Id).Chunk(1000))
        {
            var ids = chunk.ToList();
            var values = await (from v in db.CustomFieldValues.AsNoTracking() join f in db.CustomFields on v.FieldId equals f.Id
                                where ids.Contains(v.AssetId) && f.IsActive select new { v.AssetId, f.Name, v.Display }).ToListAsync(ct);
            foreach (var v in values) output[index[v.AssetId]][CustomPrefix + v.Name.ToUpperInvariant()] = v.Display;
        }
    }
}

public sealed class AuditReportRow
{
    public DateTimeOffset At { get; init; }
    public string User { get; init; } = "";
    public string Action { get; init; } = "";
    public string RecordType { get; init; } = "";
    public string? AssetTag { get; init; }
    public string? Changes { get; init; }
    public string? Source { get; init; }
}

public sealed class AuditDataset : ReportDataset<AuditReportRow>
{
    public override string Name => "audit";
    public override string Permission => Permissions.AuditRead;
    public override bool SupportsDepartmentScope => false;

    protected override IQueryable<AuditReportRow> Query(CustodiaDbContext db, ReportViewer viewer) =>
        db.AuditEvents.AsNoTracking().Where(e => e.OrganisationId == viewer.Scope.OrganisationId).Select(e => new AuditReportRow
        {
            At = e.At, User = e.ActorName, Action = e.Action, RecordType = e.RecordType, Changes = e.ChangesJson, Source = e.Source,
            AssetTag = db.Assets.Where(a => a.Id == e.RecordId).Select(a => a.Tag).FirstOrDefault(),
        });
}

public sealed class StocktakeReportRow
{
    public string Stocktake { get; init; } = "";
    public string StocktakeStatus { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public string? Tag { get; init; }
    public string? Name { get; init; }
    public string? SerialNumber { get; init; }
    public string? Code { get; init; }
    public string Outcome { get; init; } = "";
    public string? ExpectedLocation { get; init; }
    public string? FoundLocation { get; init; }
    public string? ExpectedCondition { get; init; }
    public string? FoundCondition { get; init; }
    public string? Note { get; init; }
    public string? CountedBy { get; init; }
    public DateTimeOffset? CountedAt { get; init; }
    public string Resolution { get; init; } = "";
}

public sealed class StocktakeDataset : ReportDataset<StocktakeReportRow>
{
    public override string Name => "stocktakes";
    public override string Permission => Permissions.StocktakeRun;

    protected override IQueryable<StocktakeReportRow> Query(CustodiaDbContext db, ReportViewer viewer)
    {
        var visible = viewer.Scope.Apply(db.Assets);
        var items = db.StocktakeItems.AsNoTracking();
        // Department users see only their own assets, which also leaves out unknown codes.
        if (viewer.Scope.DepartmentIds is not null) items = items.Where(i => visible.Any(a => a.Id == i.AssetId));
        return from i in items
               join s in db.Stocktakes on i.StocktakeId equals s.Id
               where s.OrganisationId == viewer.Scope.OrganisationId
               select new StocktakeReportRow
               {
                   Stocktake = s.Name, StocktakeStatus = (string)(object)s.Status, StartedAt = s.CreatedAt, Code = i.Code, Outcome = (string)(object)i.Outcome,
                   Tag = db.Assets.Where(a => a.Id == i.AssetId).Select(a => a.Tag).FirstOrDefault(),
                   Name = db.Assets.Where(a => a.Id == i.AssetId).Select(a => a.Name).FirstOrDefault(),
                   SerialNumber = db.Assets.Where(a => a.Id == i.AssetId).Select(a => a.SerialNumber).FirstOrDefault(),
                   ExpectedLocation = db.Locations.Where(l => l.Id == i.ExpectedLocationId).Select(l => l.Name).FirstOrDefault(),
                   FoundLocation = db.Locations.Where(l => l.Id == i.FoundLocationId).Select(l => l.Name).FirstOrDefault(),
                   ExpectedCondition = (string?)(object?)i.ExpectedCondition, FoundCondition = (string?)(object?)i.FoundCondition, Note = i.Note,
                   CountedBy = db.Users.Where(u => u.Id == i.CountedBy).Select(u => u.DisplayName).FirstOrDefault(), CountedAt = i.CountedAt,
                   Resolution = (string)(object)i.Resolution,
               };
    }
}

public sealed class LoanReportRow
{
    public string? Tag { get; init; }
    public string? Name { get; init; }
    public string? Person { get; init; }
    public string? PersonEmail { get; init; }
    public string Status { get; init; } = "";
    public DateOnly From { get; init; }
    public DateOnly Due { get; init; }
    public DateTimeOffset? ReturnedAt { get; init; }
    public string? Note { get; init; }
}

public sealed class LoanDataset : ReportDataset<LoanReportRow>
{
    public override string Name => "loans";
    public override string Permission => Permissions.AssetsRead;

    protected override IQueryable<LoanReportRow> Query(CustodiaDbContext db, ReportViewer viewer) =>
        from l in db.Loans.AsNoTracking()
        join a in viewer.Scope.Apply(db.Assets) on l.AssetId equals a.Id
        join p in db.People on l.PersonId equals p.Id
        select new LoanReportRow
        {
            Tag = a.Tag, Name = a.Name, Person = p.Name, PersonEmail = p.Email, Status = (string)(object)l.Status, From = l.From, Due = l.Due, ReturnedAt = l.ReturnedAt, Note = l.Note,
        };
}

public sealed class MaintenanceReportRow
{
    public string? Tag { get; init; }
    public string? Name { get; init; }
    public string Kind { get; init; } = "";
    public string Title { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Supplier { get; init; }
    public DateTimeOffset OpenedAt { get; init; }
    public DateOnly? CompletedOn { get; init; }
    public string? Outcome { get; init; }
    public decimal? Cost { get; init; }
    public string? Currency { get; init; }
    public string? Reference { get; init; }
    public DateOnly? ValidUntil { get; init; }
    public string? Notes { get; init; }
}

public sealed class MaintenanceDataset : ReportDataset<MaintenanceReportRow>
{
    public override string Name => "maintenance";
    public override string Permission => Permissions.AssetsRead;

    protected override IQueryable<MaintenanceReportRow> Query(CustodiaDbContext db, ReportViewer viewer) =>
        from j in db.MaintenanceJobs.AsNoTracking()
        join a in viewer.Scope.Apply(db.Assets) on j.AssetId equals a.Id
        select new MaintenanceReportRow
        {
            Tag = a.Tag, Name = a.Name, Kind = (string)(object)j.Kind, Title = j.Title, Status = (string)(object)j.Status, OpenedAt = j.CreatedAt, CompletedOn = j.CompletedOn,
            Supplier = db.Suppliers.Where(s => s.Id == j.SupplierId).Select(s => s.Name).FirstOrDefault(), Outcome = (string?)(object?)j.Outcome,
            Cost = j.Cost, Currency = j.Currency, Reference = j.Reference, ValidUntil = j.ValidUntil, Notes = j.Notes,
        };
}
