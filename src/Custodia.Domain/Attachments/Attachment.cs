using Custodia.Domain.Common;

namespace Custodia.Domain.Attachments;

public enum AttachmentKind { Photo, SerialLabel, Damage, Condition, Document }

/// <summary>A photo or document on an asset. The bytes live in the customer's file storage, not the database.</summary>
public sealed class Attachment : MutableEntity
{
    private Attachment() { }

    public Attachment(Guid organisationId, Guid assetId, Guid uploadId, string fileName, string contentType, long size, string sha256,
        bool hasThumbnail, Guid? addedBy, string storedIn)
    {
        (OrganisationId, AssetId, UploadId, ContentType, Size, Sha256, HasThumbnail, AddedBy, StoredIn) =
            (organisationId, assetId, uploadId, contentType, size, sha256, hasThumbnail, addedBy, storedIn);
        FileName = Guard.Required(fileName, "File name", 200);
    }

    public Guid AssetId { get; private set; }
    /// <summary>Chosen by the client, so a phone that retries after losing its connection does not add the photo twice.</summary>
    public Guid UploadId { get; private set; }
    public AttachmentKind Kind { get; private set; }
    public string? Caption { get; private set; }
    /// <summary>For display only. Never used to build a storage path.</summary>
    public string FileName { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public long Size { get; private set; }
    public string Sha256 { get; private set; } = "";
    public bool HasThumbnail { get; private set; }
    public Guid? AddedBy { get; private set; }
    /// <summary>Someone chose this as the asset's main photo. Until then the first photo is used.</summary>
    public bool IsMain { get; private set; }

    /// <summary>The storage that holds this file, so it still opens after new files start going somewhere else. Empty is the server's folder.</summary>
    public string StoredIn { get; private set; } = "";
    public string StorageKey => $"attachments/{Id:N}";
    public string ThumbnailKey => $"attachments/{Id:N}-thumbnail";

    public void SetMain(bool main)
    {
        if (main && !HasThumbnail) throw new DomainException("Only a photo can be the main photo.");
        IsMain = main;
    }

    public void Describe(AttachmentKind kind, string? caption)
    {
        if (kind == AttachmentKind.Document == ContentType.StartsWith("image/", StringComparison.Ordinal))
            throw new DomainException(kind == AttachmentKind.Document ? "Choose a photo type for an image." : "This file is a document, not a photo.", "Kind");
        Kind = kind;
        Caption = Guard.Optional(caption, "Caption", 500);
    }
}
