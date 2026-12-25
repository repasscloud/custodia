using System.Security.Cryptography;
using Custodia.Api.Access;
using Custodia.Api.Assets;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Attachments;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Attachments;
using Custodia.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Attachments;

public static class AttachmentEndpoints
{
    private const int MaxPerAsset = 100;

    public static void MapAttachments(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").WithTags("Attachments");
        group.MapGet("/assets/{assetId:guid}/attachments", List).Requires(Permissions.AssetsRead);
        group.MapPost("/assets/{assetId:guid}/attachments", Upload).DisableAntiforgery().Requires(Permissions.AttachmentsWrite)
            // A little above the file limit, to leave room for the rest of the form.
            .WithMetadata(new RequestSizeLimitAttribute(UploadInspector.MaxBytes + 64 * 1024));
        group.MapGet("/attachments/{id:guid}/content", (Guid id, HttpResponse response, FileStorage storage, AssetContext x, CancellationToken ct) =>
            Content(id, thumbnail: false, response, storage, x, ct)).Requires(Permissions.AssetsRead);
        group.MapGet("/attachments/{id:guid}/thumbnail", (Guid id, HttpResponse response, FileStorage storage, AssetContext x, CancellationToken ct) =>
            Content(id, thumbnail: true, response, storage, x, ct)).Requires(Permissions.AssetsRead);
        group.MapPut("/attachments/{id:guid}", Update).Requires(Permissions.AttachmentsWrite);
        group.MapPost("/attachments/{id:guid}/main", MakeMain).Requires(Permissions.AttachmentsWrite);
        group.MapDelete("/attachments/{id:guid}", Delete).Requires(Permissions.AssetsWrite);
    }

    private static async Task<Attachment> LoadAsync(Guid id, AssetContext x, CancellationToken ct)
    {
        var visible = (await x.ScopeAsync(ct)).Apply(x.Db.Assets);
        return await x.Db.Attachments.SingleOrDefaultAsync(a => a.Id == id && visible.Any(v => v.Id == a.AssetId), ct)
            ?? throw ApiException.NotFound("Attachment");
    }

    private static IQueryable<AttachmentDto> Project(AssetContext x, IQueryable<Attachment> attachments) =>
        from a in attachments
        select new AttachmentDto(a.Id, a.Version, a.AssetId, (string)(object)a.Kind, a.Caption, a.FileName, a.ContentType, a.Size, a.Sha256,
            a.HasThumbnail, x.Db.Users.Where(u => u.Id == a.AddedBy).Select(u => u.DisplayName).FirstOrDefault(), a.CreatedAt);

    private static async Task<List<AttachmentDto>> List(Guid assetId, AssetContext x, CancellationToken ct)
    {
        await x.LoadAsync(assetId, ct);
        return await Project(x, x.Db.Attachments.AsNoTracking().Where(a => a.AssetId == assetId).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)).ToListAsync(ct);
    }

    private static async Task<IResult> Upload(Guid assetId, IFormFile file, [FromForm] string kind, [FromForm] string? caption, [FromForm] Guid? uploadId,
        FileStorage storage, AssetContext x, CancellationToken ct)
    {
        var asset = await x.LoadAsync(assetId, ct);
        var upload = uploadId ?? Guid.CreateVersion7();
        if (await Existing() is { } earlier) return Results.Ok(earlier);

        if (file.Length is 0 or > UploadInspector.MaxBytes) throw new DomainException($"Files must be between 1 byte and {UploadInspector.MaxBytes / 1024 / 1024} MB.", "File");
        if (await x.Db.Attachments.CountAsync(a => a.AssetId == assetId, ct) >= MaxPerAsset)
            throw new DomainException($"An asset can have at most {MaxPerAsset} attachments.");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var clean = await UploadInspector.InspectAsync(buffer.ToArray(), ct);

        var files = await storage.CurrentAsync(ct);
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (clean.ContentType == "image/jpeg") name = Path.ChangeExtension(name, ".jpg");
        var attachment = new Attachment(asset.OrganisationId, assetId, upload, name, clean.ContentType, clean.Content.Length,
            Convert.ToHexStringLower(SHA256.HashData(clean.Content)), clean.Thumbnail is not null, x.Current.Id, files.Location);
        attachment.Describe(AssetWriter.ParseEnum<AttachmentKind>(kind, "Kind"), caption);

        // Files first: a leftover file is harmless, but a record without its file is a broken photo.
        try
        {
            await files.SaveAsync(attachment.StorageKey, new MemoryStream(clean.Content), ct);
            if (clean.Thumbnail is { } small) await files.SaveAsync(attachment.ThumbnailKey, new MemoryStream(small), ct);
            x.Db.Add(attachment);
            x.Db.Audit(asset.OrganisationId, "attachment_added", "Asset", assetId, new { attachment.Id, attachment.FileName, Kind = attachment.Kind.ToString() });
            await x.Db.SaveChangesAsync(ct);
        }
        catch (Exception e)
        {
            await RemoveFiles(storage, attachment);
            // The same upload arriving twice at once: both succeed, and only one is kept.
            x.Db.ChangeTracker.Clear();
            if (e is DbUpdateException && await Existing() is { } winner) return Results.Ok(winner);
            throw;
        }
        return Results.Created($"/api/attachments/{attachment.Id}/content", await Project(x, x.Db.Attachments.Where(a => a.Id == attachment.Id)).SingleAsync(ct));

        Task<AttachmentDto?> Existing() => Project(x, x.Db.Attachments.AsNoTracking().Where(a => a.AssetId == assetId && a.UploadId == upload)).SingleOrDefaultAsync(ct);
    }

    private static async Task<IResult> Content(Guid id, bool thumbnail, HttpResponse response, FileStorage storage, AssetContext x, CancellationToken ct)
    {
        var attachment = await LoadAsync(id, x, ct);
        if (thumbnail && !attachment.HasThumbnail) throw ApiException.NotFound("Thumbnail");
        Stream stream;
        try { stream = await (await storage.AtAsync(attachment.StoredIn, ct)).OpenAsync(thumbnail ? attachment.ThumbnailKey : attachment.StorageKey, ct); }
        catch (IOException) { throw ApiException.NotFound("The stored file"); }
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        // The content never changes, but only the signed-in user's own device may keep a copy.
        response.Headers.CacheControl = "private, max-age=86400";
        return Results.File(stream, attachment.ContentType, attachment.FileName);
    }

    private static async Task<IResult> Update(Guid id, AttachmentInput input, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        var attachment = await LoadAsync(id, x, ct);
        http.RequireMatch(attachment);
        attachment.Describe(AssetWriter.ParseEnum<AttachmentKind>(input.Kind, "Kind"), input.Caption);
        await x.Db.SaveChangesAsync(ct);
        return Results.Ok(new RecordVersion(attachment.Id, attachment.Version));
    }

    /// <param name="unlessChosen">Leaves a main photo that somebody has already chosen, so that a move from a standalone register never replaces it.</param>
    private static async Task<IResult> MakeMain(Guid id, bool? unlessChosen, HttpRequest http, AssetContext x, CancellationToken ct)
    {
        var attachment = await LoadAsync(id, x, ct);
        await using var transaction = await x.Db.Database.BeginTransactionAsync(ct);
        // Changes nothing, but holds the asset's row, so people choosing at the same moment take turns and one main photo is left.
        await x.Db.Assets.Where(a => a.Id == attachment.AssetId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version), ct);
        // Read again now that it is this request's turn: the photo may have changed or gone while it waited.
        await x.Db.Entry(attachment).ReloadAsync(ct);
        if (x.Db.Entry(attachment).State == EntityState.Detached) throw ApiException.NotFound("Attachment");
        http.RequireMatch(attachment);
        var others = await x.Db.Attachments.Where(a => a.AssetId == attachment.AssetId && a.IsMain && a.Id != id).ToListAsync(ct);
        if (unlessChosen == true && others.Count > 0) return Results.Ok(new RecordVersion(attachment.Id, attachment.Version));
        foreach (var other in others) other.SetMain(false);
        attachment.SetMain(true);
        x.Db.Audit(attachment.OrganisationId, "main_photo_chosen", "Asset", attachment.AssetId, new { attachment.Id, attachment.FileName });
        await x.Db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new RecordVersion(attachment.Id, attachment.Version));
    }

    private static async Task<IResult> Delete(Guid id, HttpRequest http, FileStorage storage, AssetContext x, CancellationToken ct)
    {
        var attachment = await LoadAsync(id, x, ct);
        http.RequireMatch(attachment);
        x.Db.Remove(attachment);
        x.Db.Audit(attachment.OrganisationId, "attachment_deleted", "Asset", attachment.AssetId, new { attachment.Id, attachment.FileName, attachment.Sha256 });
        await x.Db.SaveChangesAsync(ct);
        await RemoveFiles(storage, attachment);
        return Results.NoContent();
    }

    private static async Task RemoveFiles(FileStorage storage, Attachment attachment)
    {
        foreach (var key in new[] { attachment.StorageKey, attachment.ThumbnailKey })
            try { await (await storage.AtAsync(attachment.StoredIn, CancellationToken.None)).DeleteAsync(key, CancellationToken.None); }
            catch (Exception e) when (e is IOException or StorageException) { /* An unreferenced file is only wasted space. */ }
    }
}
