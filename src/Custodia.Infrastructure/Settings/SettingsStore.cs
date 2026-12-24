using System.Text.Json;
using Custodia.Domain.Settings;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.People;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Settings;

/// <summary>Encrypts secrets with a key kept outside the database, so a stolen database backup does not reveal them.</summary>
public interface ISecretProtector
{
    bool IsAvailable { get; }
    string Protect(string secret);
    /// <summary>Null when the key that encrypted it is gone.</summary>
    string? Unprotect(string encrypted);
}

/// <param name="Version">0 when nothing has been saved yet.</param>
public sealed record Saved<T>(T? Value, string? Secret, int Version);

/// <param name="Current">Null means new files go to the server's folder.</param>
public sealed record SavedStorage(S3Settings? Current, IReadOnlyList<S3Settings> Older);

/// <summary>Settings saved in the app. Settings in the server's environment take priority over these.</summary>
public sealed class SettingsStore(CustodiaDbContext db, ISecretProtector secrets, EmailSettings serverEmail)
{
    private const string Email = "email", Storage = "storage", Sso = "sso", People = "directory";

    public bool EmailIsManaged => serverEmail.Host is not null;
    public async Task<EmailSettings> EmailAsync(CancellationToken ct) => InUse(await SavedEmailAsync(ct));
    /// <summary>What the server really uses, given what is saved.</summary>
    public EmailSettings InUse(Saved<EmailSettings> saved) => EmailIsManaged ? serverEmail : saved.Value ?? new();

    public async Task<Saved<EmailSettings>> SavedEmailAsync(CancellationToken ct)
    {
        var saved = await Load<EmailSettings>(Email, ct);
        return saved with { Value = saved.Value is null ? null : (saved.Value with { Secret = saved.Secret }).WithoutTokenAsUser() };
    }

    public Task SaveAsync(Guid organisationId, EmailSettings settings, int version, CancellationToken ct) =>
        Save(organisationId, Email, settings with { Secret = null }, settings.Secret, version, ct);

    /// <summary>Null when it is not set up, or its secret can no longer be read.</summary>
    public async Task<SsoSettings?> SsoAsync(CancellationToken ct) => (await SavedSsoAsync(ct)).Value is { Secret: not null } sso ? sso : null;

    public async Task<Saved<SsoSettings>> SavedSsoAsync(CancellationToken ct)
    {
        var saved = await Load<SsoSettings>(Sso, ct);
        return saved with { Value = saved.Value is null ? null : saved.Value with { Secret = saved.Secret } };
    }

    public Task SaveAsync(Guid organisationId, SsoSettings settings, int version, CancellationToken ct) => Save(organisationId, Sso, settings with { Secret = null }, settings.Secret, version, ct);

    public async Task<Saved<DirectorySettings>> SavedDirectoryAsync(CancellationToken ct)
    {
        var saved = await Load<DirectorySettings>(People, ct);
        return saved with { Value = saved.Value is null ? null : saved.Value with { Secret = saved.Secret } };
    }

    public Task SaveAsync(Guid organisationId, DirectorySettings settings, int version, CancellationToken ct) => Save(organisationId, People, settings with { Secret = null }, settings.Secret, version, ct);

    /// <summary>A bucket whose secret can no longer be read comes back with an access key and no secret.</summary>
    public async Task<Saved<SavedStorage>> SavedStorageAsync(CancellationToken ct)
    {
        var saved = await Load<SavedStorage>(Storage, ct);
        if (saved.Value is null) return saved;
        var keys = saved.Secret is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(saved.Secret)!;
        S3Settings WithKey(S3Settings s) => s with { SecretKey = keys.GetValueOrDefault(s.Location) };
        return saved with { Value = new(saved.Value.Current is { } current ? WithKey(current) : null, [.. saved.Value.Older.Select(WithKey)]) };
    }

    public Task SaveAsync(Guid organisationId, SavedStorage storage, int version, CancellationToken ct)
    {
        var all = storage.Older.Concat(storage.Current is null ? [] : [storage.Current]);
        var keys = all.Where(s => s.SecretKey is not null).DistinctBy(s => s.Location).ToDictionary(s => s.Location, s => s.SecretKey!);
        return Save(organisationId, Storage,
            new SavedStorage(storage.Current is null ? null : storage.Current with { SecretKey = null }, [.. storage.Older.Select(s => s with { SecretKey = null })]),
            keys.Count == 0 ? null : JsonSerializer.Serialize(keys), version, ct);
    }

    private async Task<Saved<T>> Load<T>(string name, CancellationToken ct) where T : class
    {
        var row = await db.ServerSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Name == name, ct);
        return row is null ? new(null, null, 0) : new(JsonSerializer.Deserialize<T>(row.Values), row.Secret is null ? null : secrets.Unprotect(row.Secret), row.Version);
    }

    /// <param name="version">The version the change is based on. If the row has moved on since it was read, nothing is saved.</param>
    private async Task Save<T>(Guid organisationId, string name, T value, string? secret, int version, CancellationToken ct)
    {
        var row = await db.ServerSettings.SingleOrDefaultAsync(s => s.Name == name, ct);
        if ((row?.Version ?? 0) != version) throw new DbUpdateConcurrencyException();
        if (row is null) db.Add(row = new ServerSetting(organisationId, name));
        row.Values = JsonSerializer.Serialize(value);
        // Encrypting gives a new text each time, so an unchanged secret is left alone to keep the history honest.
        if (secret is null) row.Secret = null;
        else if (row.Secret is null || secrets.Unprotect(row.Secret) != secret) row.Secret = secrets.Protect(secret);
        await db.SaveChangesAsync(ct);
    }
}
