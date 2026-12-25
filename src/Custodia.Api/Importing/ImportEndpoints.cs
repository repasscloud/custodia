using System.Data;
using System.Text;
using System.Text.Json;
using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Domain.Importing;
using Custodia.Infrastructure.Importing;
using Custodia.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Importing;

/// <summary>Upload, map, preview, commit. Only commit changes the register.</summary>
public static class ImportEndpoints
{
    private static readonly TimeSpan KeepUnfinished = TimeSpan.FromDays(7);

    public static void MapImports(this IEndpointRouteBuilder app)
    {
        var imports = app.MapGroup("/api/imports").WithTags("Import").Requires(Permissions.AssetsImport);
        // No cookies are used for sign-in, so cross-site request forgery does not apply to this form upload.
        imports.MapPost("/", Upload).DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(SpreadsheetReader.MaxFileBytes + 64 * 1024));
        imports.MapGet("/", List);
        imports.MapPost("/{id:guid}/preview", Preview);
        imports.MapPost("/{id:guid}/commit", Commit);
        imports.MapPost("/{id:guid}/errors.csv", ErrorsCsv);
        imports.MapPost("/{id:guid}/undo", Undo).Requires(Permissions.AssetsArchive);
        imports.MapPost("/register", MoveRegister).Requires(Permissions.StructureWrite).WithMetadata(new RequestSizeLimitAttribute(SpreadsheetReader.MaxFileBytes));

        var presets = app.MapGroup("/api/import-presets").WithTags("Import").Requires(Permissions.AssetsImport);
        presets.MapGet("/", async (AssetContext x, CancellationToken ct) =>
            (await x.Db.ImportPresets.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct)).Select(Map));
        presets.MapPost("/", async (ImportPresetInput input, AssetContext x, CancellationToken ct) =>
        {
            var preset = new ImportPreset(x.Current.OrganisationId, input.Name, Serialize(input.Options));
            x.Db.Add(preset);
            await x.Db.SaveChangesAsync(ct);
            return Results.Created($"/api/import-presets/{preset.Id}", Map(preset));
        });
        presets.MapPut("/{id:guid}", async (Guid id, ImportPresetInput input, HttpRequest http, AssetContext x, CancellationToken ct) =>
        {
            var preset = await x.Db.ImportPresets.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Preset");
            http.RequireMatch(preset);
            preset.Update(input.Name, Serialize(input.Options));
            await x.Db.SaveChangesAsync(ct);
            return Map(preset);
        });
        presets.MapDelete("/{id:guid}", async (Guid id, AssetContext x, CancellationToken ct) =>
        {
            x.Db.Remove(await x.Db.ImportPresets.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Preset"));
            await x.Db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static string Serialize(ImportOptions? options) =>
        options?.Mapping is null ? throw new DomainException("Choose the columns to save.", "Mapping") : JsonSerializer.Serialize(options);

    private static ImportPresetDto Map(ImportPreset p) => new(p.Id, p.Version, p.Name, JsonSerializer.Deserialize<ImportOptions>(p.OptionsJson)!);

    private static async Task<IResult> Upload(IFormFile file, AssetContext x, AssetImporter importer, FileStorage storage, CancellationToken ct)
    {
        if (file.Length > SpreadsheetReader.MaxFileBytes) throw new DomainException($"The file is larger than {SpreadsheetReader.MaxFileBytes / 1024 / 1024} MB.");
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var sheet = SpreadsheetReader.Read(buffer.ToArray());
        var (targets, suggested) = await importer.SuggestAsync(sheet, ct);

        var files = await storage.CurrentAsync(ct);
        var job = new ImportJob(x.Current.OrganisationId, file.FileName, x.Current.Required.Id, x.Now, files.Location);
        buffer.Position = 0;
        await files.SaveAsync(job.StorageKey, buffer, ct);
        x.Db.Add(job);
        await x.Db.SaveChangesAsync(ct);
        await RemoveLeftovers(x, storage, ct);
        return Results.Created($"/api/imports/{job.Id}", new ImportUpload(job.Id, job.FileName, sheet.Rows.Count, sheet.Columns,
            sheet.Rows.Take(5).Select(r => (IReadOnlyList<string>)r.Cells).ToList(), suggested, targets));
    }

    private const int AtOnce = 20;

    /// <summary>Spreadsheets hold names and email addresses, so they are not kept: neither those that nobody finished importing, nor those that could not be deleted after their import.</summary>
    private static async Task RemoveLeftovers(AssetContext x, FileStorage storage, CancellationToken ct)
    {
        var before = x.Now - KeepUnfinished;
        var leftovers = x.Db.ImportJobs.AsNoTracking().Where(j => j.HasFile && (j.Status != ImportStatus.Uploaded || j.CreatedAt < before));
        // Each storage by itself, and in any order, so that neither a bucket that is gone nor one stubborn file holds up the rest.
        foreach (var place in await leftovers.Select(j => j.StoredIn).Distinct().ToListAsync(ct))
        {
            // Databases disagree about random order: MySQL's UUID() follows the clock. So start anywhere, then shuffle here.
            var here = leftovers.Where(j => j.StoredIn == place);
            var start = Random.Shared.Next(Math.Max(1, await here.CountAsync(ct) - AtOnce + 1));
            var batch = await here.OrderBy(j => j.Id).Skip(start).Take(AtOnce).ToArrayAsync(ct);
            Random.Shared.Shuffle(batch);
            foreach (var old in batch)
            {
                // The record changes only after its file is gone, so what fails now is tried again next time.
                if (!await RemoveFile(x, storage, old)) break;
                // The status is checked again in case it is being imported right now.
                await x.Db.ImportJobs.Where(j => j.Id == old.Id && j.Status == ImportStatus.Uploaded).ExecuteDeleteAsync(ct);
            }
        }
    }

    private static async Task<bool> RemoveFile(AssetContext x, FileStorage storage, ImportJob job)
    {
        try { await (await storage.AtAsync(job.StoredIn, CancellationToken.None)).DeleteAsync(job.StorageKey, CancellationToken.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or StorageException) { return false; }
        await x.Db.ImportJobs.Where(j => j.Id == job.Id && j.Status != ImportStatus.Uploaded).ExecuteUpdateAsync(s => s.SetProperty(j => j.HasFile, false), CancellationToken.None);
        return true;
    }

    private static async Task<List<ImportJobDto>> List(AssetContext x, CancellationToken ct) =>
        await (from j in x.Db.ImportJobs join u in x.Db.Users on j.CreatedBy equals u.Id
               orderby j.CreatedAt descending, j.Id descending
               select new ImportJobDto(j.Id, j.FileName, u.DisplayName, j.CreatedAt, j.Status.ToString(), j.Created, j.Updated, j.Skipped, j.CommittedAt))
            .Take(100).ToListAsync(ct);

    private static async Task<ImportResult> Run(Guid id, ImportOptions options, bool commit, AssetContext x, AssetImporter importer, FileStorage storage, CancellationToken ct)
    {
        var job = await x.Db.ImportJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct) ?? throw ApiException.NotFound("Import");
        // A repeated commit, for example after a lost connection, reports the first result and changes nothing.
        if (job.Status != ImportStatus.Uploaded)
            return commit && job.Status == ImportStatus.Committed
                ? new(job.Id, job.Status.ToString(), job.Created, job.Updated, 0, job.Skipped, [], [], [])
                : throw new DomainException("This import has already been completed.");

        using var buffer = new MemoryStream();
        try { await using var stored = await (await storage.AtAsync(job.StoredIn, ct)).OpenAsync(job.StorageKey, ct); await stored.CopyToAsync(buffer, ct); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Finishing an import deletes its spreadsheet, so somebody else may have done that just now.
            if (!await x.Db.ImportJobs.AnyAsync(j => j.Id == id && j.Status == ImportStatus.Uploaded, ct)) throw ApiException.Conflict();
            throw new DomainException("The uploaded spreadsheet is missing from the server. Upload it again.");
        }
        var sheet = SpreadsheetReader.Read(buffer.ToArray());
        var scope = await x.ScopeAsync(ct);
        x.Current.Source = job.AuditSource;

        await using var transaction = await x.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var result = await importer.RunAsync(job, sheet, options, scope, x.Current.Can(Permissions.StructureWrite), ct);
        // Leaving without a commit rolls everything back. That is what makes this a preview.
        if (!commit) return result;
        if (result.Invalid > 0 && !options.SkipInvalidRows)
            throw new DomainException($"{result.Invalid} rows have problems. Fix them, or choose to skip them.");

        var tracked = await x.Db.ImportJobs.SingleAsync(j => j.Id == id, ct);
        tracked.Commit(result.Created, result.Updated, result.Invalid, x.Now);
        x.Db.Audit(x.Current.OrganisationId, "imported", nameof(ImportJob), id, new { job.FileName, result.Created, result.Updated, Skipped = result.Invalid });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await RemoveFile(x, storage, job); // never read again; if this fails, a later upload tries again
        return result with { Status = tracked.Status.ToString() };
    }

    private static Task<ImportResult> Preview(Guid id, ImportOptions options, AssetContext x, AssetImporter importer, FileStorage storage, CancellationToken ct) =>
        Run(id, options, commit: false, x, importer, storage, ct);

    private static Task<ImportResult> Commit(Guid id, ImportOptions options, AssetContext x, AssetImporter importer, FileStorage storage, CancellationToken ct) =>
        Run(id, options, commit: true, x, importer, storage, ct);

    private static async Task<IResult> ErrorsCsv(Guid id, ImportOptions options, AssetContext x, AssetImporter importer, FileStorage storage, CancellationToken ct)
    {
        var result = await Run(id, options, commit: false, x, importer, storage, ct);
        static string Quote(string? value) => $"\"{SpreadsheetSafety.Csv(value).Replace("\"", "\"\"")}\"";
        var csv = new StringBuilder("Row,Asset tag,Column,Problem\r\n");
        foreach (var e in result.Errors) csv.Append($"{e.Row},{Quote(e.Tag)},{Quote(e.Column)},{Quote(e.Message)}\r\n");
        // The byte order mark makes Excel read accented characters correctly.
        return Results.File(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv", "import-problems.csv");
    }

    /// <summary>
    /// Brings a standalone register here. With check, says what would happen and changes nothing. It is recorded as an import, so it is
    /// listed and undone like one. Sending it again moves only what is not here yet.
    /// </summary>
    private static async Task<RegisterMoveResult> MoveRegister(RegisterMove register, AssetContext x, AssetImporter importer, CancellationToken ct, bool check = false)
    {
        // It brings departments, people and places that everyone shares.
        x.Current.RequireWholeOrganisation();
        var job = new ImportJob(x.Current.OrganisationId, "Standalone register", x.Current.Required.Id, x.Now, storedIn: null);
        x.Current.Source = job.AuditSource;
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        var result = await importer.MoveAsync(register, await x.ScopeAsync(ct), x.Current.Can(Permissions.FieldsWrite), ct);
        if (check) return result;
        if (result.Problems.Count > 0 && !register.LeaveOutProblems)
            throw new DomainException($"{result.Problems.Count} assets cannot be moved. Fix them, or choose to leave them out.");
        if (result.Moved == 0) return result;
        job.Commit(result.Moved, 0, result.Problems.Count, x.Now);
        x.Db.Add(job);
        x.Db.Audit(x.Current.OrganisationId, "imported", nameof(ImportJob), job.Id, new { job.FileName, Created = result.Moved, Skipped = result.Problems.Count });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result with { ImportId = job.Id };
    }

    /// <summary>With check, says what would happen and changes nothing.</summary>
    private static async Task<ImportUndoResult> Undo(Guid id, AssetContext x, AssetImporter importer, CancellationToken ct, bool check = false)
    {
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        var job = await x.Db.ImportJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct) ?? throw ApiException.NotFound("Import");
        job.Undo();
        var result = await importer.UndoAsync(job, await x.ScopeAsync(ct), ct);
        if (result.Restored + result.Archived == 0)
            throw new DomainException(result.Problems.Select(p => p.Message).Distinct().ToList() is [var only]
                ? $"Nothing can be undone. {only}" : "Nothing can be undone, because these assets have been changed since.");
        if (check) return result;
        // Tracked and saved here, so of two people undoing at once only one succeeds.
        (await x.Db.ImportJobs.SingleAsync(j => j.Id == id, ct)).Undo();
        x.Db.Audit(x.Current.OrganisationId, "import_undone", nameof(ImportJob), id, new { result.Restored, result.Archived, result.Skipped });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }
}
