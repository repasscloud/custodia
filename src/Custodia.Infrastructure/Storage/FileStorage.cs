using System.Collections.Concurrent;
using Custodia.Infrastructure.Settings;
using Microsoft.Extensions.Configuration;

namespace Custodia.Infrastructure.Storage;

/// <summary>Where new files go, and the other storage that older files may still be in.</summary>
/// <param name="S3">Null means new files go to the folder.</param>
/// <param name="IsManaged">The environment chooses the storage, so the app cannot.</param>
public sealed record StorageSettings(string RootPath, S3Settings? S3, IReadOnlyList<S3Settings> Older, bool IsManaged = false)
{
    public static StorageSettings Read(IConfiguration configuration)
    {
        var storage = configuration.GetSection("Storage");
        var main = Bucket(storage.GetSection("S3"));
        var older = storage.GetSection("Older").GetChildren().Select(Bucket).OfType<S3Settings>().ToList();
        var toS3 = storage["Provider"]?.ToUpperInvariant() switch
        {
            null or "" or "FILESYSTEM" => false,
            "S3" => true,
            _ => throw new StorageException("Storage__Provider must be FileSystem or S3."),
        };
        if (toS3 && main is null) throw new StorageException("Storage__Provider is S3, but Storage__S3__Bucket is not set.");
        // Going back to the folder keeps the bucket readable, so its files still open.
        if (!toS3 && main is not null) older.Add(main);
        return new(storage["RootPath"] ?? Path.Combine(AppContext.BaseDirectory, "data", "files"), toS3 ? main : null, older, main is not null || !string.IsNullOrEmpty(storage["Provider"]));
    }

    private static S3Settings? Bucket(IConfigurationSection s) => string.IsNullOrWhiteSpace(s["Bucket"]) ? null
        : new S3Settings(s["Bucket"]!.Trim(), Text(s["Region"]), Text(s["Endpoint"]), Text(s["Prefix"]), Text(s["AccessKey"]), Text(s["SecretKey"]),
            !bool.TryParse(s["PathStyle"], out var path) || path, bool.TryParse(s["AllowHttp"], out var http) && http).Checked();

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Connections are shared by all requests, and made when first needed.</summary>
public sealed class S3Clients : IDisposable
{
    private readonly ConcurrentDictionary<S3Settings, Lazy<S3Store>> _buckets = new();
    public S3Store Open(S3Settings bucket) => bucket is { AccessKey: not null, SecretKey: null }
        ? throw new StorageException($"The secret key for the bucket {bucket.Bucket} cannot be read, because the server's encryption key has changed. Enter it again.")
        : _buckets.GetOrAdd(bucket, b => new(() => new S3Store(b))).Value;

    public void Dispose()
    {
        foreach (var bucket in _buckets.Values) if (bucket.IsValueCreated) bucket.Value.Dispose();
    }
}

public sealed class FileStorage(StorageSettings server, SettingsStore saved, S3Clients clients)
{
    private readonly FileSystemStore _folder = new(server.RootPath);

    /// <summary>For new files. Read it once per upload, so a record and its files always agree.</summary>
    public async Task<IFileStore> CurrentAsync(CancellationToken ct) => Open(server.IsManaged ? server.S3 : (await saved.SavedStorageAsync(ct)).Value?.Current);

    /// <summary>The storage that a record says its file is in.</summary>
    public async Task<IFileStore> AtAsync(string location, CancellationToken ct)
    {
        if (location.Length == 0) return _folder;
        if (server.Older.Prepend(server.S3).FirstOrDefault(s => s?.Location == location) is { } bucket) return clients.Open(bucket);
        var own = (await saved.SavedStorageAsync(ct)).Value;
        return clients.Open(own?.Older.Prepend(own.Current).FirstOrDefault(s => s?.Location == location)
            ?? throw new StorageException("This file is in storage that is no longer set up. Ask your administrator to add it back as older storage."));
    }

    public IFileStore Open(S3Settings? bucket) => bucket is null ? _folder : clients.Open(bucket);

    /// <summary>Writes, reads and deletes a small file, which needs every permission that Custodia uses.</summary>
    public static async Task TestAsync(IFileStore store, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        var key = $"test/{Guid.NewGuid():N}";
        byte[] sent = [.. "Custodia storage test"u8];
        try
        {
            await store.SaveAsync(key, new MemoryStream(sent), limit.Token);
            using var received = new MemoryStream();
            await using (var file = await store.OpenAsync(key, limit.Token)) await file.CopyToAsync(received, limit.Token);
            await store.DeleteAsync(key, limit.Token);
            if (!received.ToArray().AsSpan().SequenceEqual(sent)) throw new StorageException("The storage returned a different file from the one it was given.");
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new StorageException("The file storage took too long to answer. Check its address.", e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new StorageException("The server cannot write to its file storage.", e); }
    }
}
