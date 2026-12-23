namespace Custodia.Contracts;

public sealed record AttachmentDto(Guid Id, int Version, Guid AssetId, string Kind, string? Caption, string FileName, string ContentType,
    long Size, string Sha256, bool HasThumbnail, string? AddedBy, DateTimeOffset CreatedAt);
public sealed record AttachmentInput(string Kind, string? Caption);
