using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;

namespace Custodia.Infrastructure.Storage;

/// <summary>Where new files go, and the other storage that older files may still be in.</summary>
/// <param name="S3">Null means new files go to the folder.</param>
public sealed record StorageSettings(string RootPath, S3Settings? S3, IReadOnlyList<S3Settings> Older)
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
        return new(storage["RootPath"] ?? Path.Combine(AppContext.BaseDirectory, "data", "files"), toS3 ? main : null, older);
    }

    private static S3Settings? Bucket(IConfigurationSection s) => string.IsNullOrWhiteSpace(s["Bucket"]) ? null
        : new S3Settings(s["Bucket"]!.Trim(), Text(s["Region"]), Text(s["Endpoint"]), Text(s["Prefix"]), Text(s["AccessKey"]), Text(s["SecretKey"]),
            !bool.TryParse(s["PathStyle"], out var path) || path, bool.TryParse(s["AllowHttp"], out var http) && http).Checked();

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class FileStorage(StorageSettings settings) : IDisposable
{
    private readonly FileSystemStore _folder = new(settings.RootPath);
    private readonly ConcurrentDictionary<S3Settings, Lazy<S3Store>> _buckets = new();

    /// <summary>For new files. Read it once per upload, so a record and its files always agree.</summary>
    public IFileStore Current => settings.S3 is { } bucket ? Open(bucket) : _folder;

    /// <summary>The storage that a record says its file is in.</summary>
    public IFileStore At(string location) => location.Length == 0 ? _folder
        : Open(settings.Older.Prepend(settings.S3).FirstOrDefault(s => s?.Location == location)
            ?? throw new StorageException("This file is in storage that is no longer set up. Ask your administrator to add it back as older storage."));

    private S3Store Open(S3Settings bucket) => _buckets.GetOrAdd(bucket, b => new(() => new S3Store(b))).Value;

    public void Dispose()
    {
        foreach (var bucket in _buckets.Values) if (bucket.IsValueCreated) bucket.Value.Dispose();
    }
}
