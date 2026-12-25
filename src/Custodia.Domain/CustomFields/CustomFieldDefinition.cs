using System.Globalization;
using Custodia.Domain.Common;

namespace Custodia.Domain.CustomFields;

public enum CustomFieldType
{
    Text, Integer, Decimal, Currency, Date, DateTime, Checkbox, Select, MultiSelect, Url, Reference
}

/// <summary>
/// A parsed value. Display is the canonical text used for search and uniqueness; the typed members allow
/// range filters and correct sorting in the database.
/// </summary>
public sealed record CustomFieldParsedValue(
    string Display, decimal? Number = null, DateOnly? Date = null, DateTimeOffset? Instant = null);

public sealed class CustomFieldDefinition : MutableEntity
{
    private CustomFieldDefinition() { }

    public CustomFieldDefinition(
        Guid organisationId, Guid? categoryId, string name, CustomFieldType type, IEnumerable<string>? options = null)
    {
        OrganisationId = organisationId;
        CategoryId = categoryId;
        Type = type;
        Rename(name);
        SetOptions(options ?? []);
    }

    /// <summary>Null applies to every category. Otherwise applies to the category and its subcategories.</summary>
    public Guid? CategoryId { get; private set; }
    public string Name { get; private set; } = "";
    /// <summary>Fixed after creation, because existing values were validated against it.</summary>
    public CustomFieldType Type { get; private set; }
    public List<string> Options { get; private set; } = [];
    public bool IsRequired { get; set; }
    public bool IsUnique { get; set; }
    public bool IsSearchable { get; set; } = true;
    public bool IsFilterable { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }

    public void Rename(string name) => Name = Guard.Required(name, "Field name", 100);

    public void SetOptions(IEnumerable<string> options)
    {
        var cleaned = options.Select(o => Guard.Required(o, "Option", 200)).ToList();
        if (Type is CustomFieldType.Select or CustomFieldType.MultiSelect)
        {
            if (cleaned.Count == 0) throw new DomainException("A dropdown field needs at least one option.", "Options");
            if (cleaned.Any(o => o.Contains(';')))
                throw new DomainException("Options cannot contain a semicolon.", "Options");
            if (cleaned.Distinct(StringComparer.OrdinalIgnoreCase).Count() != cleaned.Count)
                throw new DomainException("Options must be different from each other.", "Options");
        }
        else if (cleaned.Count > 0) throw new DomainException("Only dropdown fields have options.", "Options");
        Options = cleaned;
    }

    /// <summary>Parses culture-independent text. Clients convert to and from local formats.</summary>
    /// <param name="kept">The value was accepted before, so a dropdown choice that has since been removed is still allowed.</param>
    public CustomFieldParsedValue Parse(string input, bool kept = false)
    {
        var text = Guard.Required(input, Name, 2000);
        var inv = CultureInfo.InvariantCulture;
        switch (Type)
        {
            case CustomFieldType.Text:
                return new(text);
            case CustomFieldType.Integer:
                return long.TryParse(text, NumberStyles.AllowLeadingSign, inv, out var whole)
                    ? new(whole.ToString(inv), whole) : throw Invalid("a whole number");
            case CustomFieldType.Decimal:
                var number = ParseDecimal(text) ?? throw Invalid("a number such as 12.5");
                return new(Format(number), number);
            case CustomFieldType.Currency:
                var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || ParseDecimal(parts[0]) is not { } amount)
                    throw Invalid("an amount and currency such as 12.50 AUD");
                return new($"{Format(amount)} {Guard.Currency(parts[1], Name)}", amount);
            case CustomFieldType.Date:
                return DateOnly.TryParseExact(text, "yyyy-MM-dd", inv, DateTimeStyles.None, out var date)
                    ? new(date.ToString("yyyy-MM-dd", inv), Date: date) : throw Invalid("a date such as 2026-12-31");
            case CustomFieldType.DateTime:
                // An offset is mandatory: guessing a time zone would silently store the wrong instant.
                string[] formats = ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];
                var hasOffset = text.EndsWith('Z') || (text.Length > 6 && text[^6] is '+' or '-' && text[^3] == ':');
                if (!hasOffset || !DateTimeOffset.TryParseExact(text, formats, inv, DateTimeStyles.None, out var at))
                    throw Invalid("a date and time with an offset such as 2026-12-31T09:00:00Z");
                var utc = at.ToUniversalTime();
                return new(utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", inv), Instant: utc);
            case CustomFieldType.Checkbox:
                return bool.TryParse(text, out var flag)
                    ? new(flag ? "true" : "false", flag ? 1 : 0) : throw Invalid("true or false");
            case CustomFieldType.Select:
                return new(MatchOption(text, kept));
            case CustomFieldType.MultiSelect:
                var chosen = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(t => MatchOption(t, kept)).ToHashSet();
                return chosen.Count == 0
                    ? throw Invalid("one or more options")
                    : new(string.Join("; ", Options.Where(chosen.Contains).Concat(chosen.Except(Options))));
            case CustomFieldType.Url:
                // Only web links, so a stored value can never run script when a client opens it.
                return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
                    ? new(uri.AbsoluteUri) : throw Invalid("a web address starting with https:// or http://");
            case CustomFieldType.Reference:
                return Guid.TryParse(text, out var id) ? new(id.ToString()) : throw Invalid("a record identifier");
            default:
                throw new InvalidOperationException($"Unhandled field type {Type}.");
        }
    }

    private string MatchOption(string text, bool kept) =>
        Options.FirstOrDefault(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase))
        ?? (kept ? text : null) ?? throw new DomainException($"{Name}: '{text}' is not one of the available options.", Name);

    private static decimal? ParseDecimal(string text) =>
        decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) && Math.Abs(value) < 1_000_000_000_000_000m ? value : null;

    private static string Format(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    private DomainException Invalid(string expected) => new($"{Name} must be {expected}.", Name);
}

public sealed class CustomFieldValue : Entity
{
    private CustomFieldValue() { }

    public CustomFieldValue(Guid assetId, CustomFieldDefinition field, string input, bool kept = false)
    {
        AssetId = assetId;
        FieldId = field.Id;
        Set(field, input, kept);
    }

    public Guid AssetId { get; private set; }
    public Guid FieldId { get; private set; }
    public string Display { get; private set; } = "";
    /// <summary>Set only for unique fields, so a database unique index can enforce the rule under concurrency.</summary>
    public string? UniqueKey { get; private set; }
    public decimal? Number { get; private set; }
    public DateOnly? Date { get; private set; }
    public DateTimeOffset? Instant { get; private set; }

    public void Set(CustomFieldDefinition field, string input, bool kept = false)
    {
        var parsed = field.Parse(input, kept);
        if (field.IsUnique && parsed.Display.Length > 200)
            throw new DomainException($"{field.Name} must be 200 characters or fewer because it is unique.", field.Name);
        (Display, Number, Date, Instant) = (parsed.Display, parsed.Number, parsed.Date, parsed.Instant);
        UniqueKey = field.IsUnique ? Guard.Normalise(parsed.Display) : null;
    }
}
