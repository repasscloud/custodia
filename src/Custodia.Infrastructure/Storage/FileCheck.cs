using System.Security.Cryptography;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Storage;

/// <param name="Problems">Files that are missing or changed, for people to read.</param>
/// <param name="Unreachable">Storage that did not answer, and how many photos and documents could not be checked because of it.</param>
public sealed record FileCheckResult(int Checked, IReadOnlyList<string> Problems, IReadOnlyDictionary<string, int> Unreachable)
{
    public bool IsComplete => Problems.Count == 0 && Unreachable.Count == 0;
}

/// <summary>Reads every photo and document and compares it with the checksum kept when it was added. Run it after a restore. It changes nothing.</summary>
public sealed class FileCheck(CustodiaDbContext db, FileStorage storage)
{
    public async Task<FileCheckResult> RunAsync(CancellationToken ct)
    {
        var files = await (from f in db.Attachments.AsNoTracking() join a in db.Assets on f.AssetId equals a.Id orderby a.Tag, f.CreatedAt, f.Id
                           select new { File = f, a.Tag }).ToListAsync(ct);
        var problems = new List<string>();
        var unreachable = new Dictionary<string, int>();
        var done = 0;
        foreach (var (file, tag) in files.Select(f => (f.File, f.Tag)))
        {
            // Once is enough: every other file there would wait and fail in the same way.
            if (unreachable.Keys.FirstOrDefault(k => k.StartsWith(Place(file.StoredIn) + ": ", StringComparison.Ordinal)) is { } known) { unreachable[known]++; continue; }
            try
            {
                var store = await storage.AtAsync(file.StoredIn, ct);
                if (await Problem(store, file.StorageKey, file.Sha256, ct) is { } problem) problems.Add($"{tag}: {file.FileName} {problem}");
                if (file.HasThumbnail && await Problem(store, file.ThumbnailKey, null, ct) is { } small) problems.Add($"{tag}: the small copy of {file.FileName} {small}");
                done++;
            }
            catch (StorageException e) { unreachable[$"{Place(file.StoredIn)}: {e.Message}"] = 1; }
        }
        return new(done, problems, unreachable);
    }

    private static string Place(string location) => location.Length == 0 ? "The files folder" : location;

    private static async Task<string?> Problem(IFileStore store, string key, string? sha256, CancellationToken ct)
    {
        try
        {
            await using var content = await store.OpenAsync(key, ct);
            var found = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct));
            return sha256 is null || found == sha256 ? null : "has changed since it was added.";
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return "is missing."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (store as FileSystemStore)?.RequireReadable();
            return "cannot be read.";
        }
    }
}
