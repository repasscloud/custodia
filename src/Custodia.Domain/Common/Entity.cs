namespace Custodia.Domain.Common;

/// <summary>A broken business rule. The message is safe to show to the user.</summary>
public sealed class DomainException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;
}

public abstract class Entity
{
    /// <summary>UUIDv7: portable across databases and roughly ordered by creation time.</summary>
    public Guid Id { get; protected set; } = Guid.CreateVersion7();

    /// <summary>For a new record that moves here from a standalone register and keeps its ID. Call it before adding the record.</summary>
    public void KeepId(Guid id) => Id = id == Guid.Empty ? throw new DomainException("A record has no ID.") : id;
}

/// <summary>A record users can edit. <see cref="Version"/> is the portable concurrency token behind the ETag.</summary>
public abstract class MutableEntity : Entity
{
    public Guid OrganisationId { get; protected set; }
    public int Version { get; private set; } = 1;
    public DateTimeOffset CreatedAt { get; protected set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Called by persistence once per saved change, never by feature code.</summary>
    public void Touch(DateTimeOffset now, bool isNew)
    {
        if (isNew) CreatedAt = now;
        else Version++;
        UpdatedAt = now;
    }
}

public static class Guard
{
    public static string Required(string? value, string field, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new DomainException($"{field} is required.", field);
        return Limit(trimmed, field, max);
    }

    public static string? Optional(string? value, string field, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : Limit(trimmed, field, max);
    }

    public static string Currency(string? value, string field)
    {
        var code = value?.Trim().ToUpperInvariant();
        if (code is not { Length: 3 } || !code.All(char.IsAsciiLetterUpper))
            throw new DomainException($"{field} must be a three-letter currency code such as AUD.", field);
        return code;
    }

    /// <summary>Form used for uniqueness, because databases disagree about case-insensitive comparison.</summary>
    public static string Normalise(string value) => value.Trim().ToUpperInvariant();

    private static string Limit(string value, string field, int max) =>
        value.Length <= max ? value : throw new DomainException($"{field} must be {max} characters or fewer.", field);
}

public static class Hierarchy
{
    /// <summary>True when putting <paramref name="id"/> under <paramref name="newParentId"/> would create a loop.</summary>
    public static bool WouldCreateCycle(Guid id, Guid? newParentId, Func<Guid, Guid?> parentOf)
    {
        var seen = new HashSet<Guid>();
        for (var current = newParentId; current is { } c; current = parentOf(c))
            // A repeat means existing data already loops; refuse rather than spin.
            if (c == id || !seen.Add(c)) return true;
        return false;
    }
}
