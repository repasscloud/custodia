using Custodia.Domain.Common;
using SkiaSharp;

namespace Custodia.Infrastructure.Attachments;

public sealed record CleanFile(string ContentType, byte[] Content, byte[]? Thumbnail);

/// <summary>
/// Decides what an upload really is from its bytes, ignoring the name and type the client claims. Images are
/// decoded and written again, which drops location and other hidden metadata and anything appended to the file.
/// </summary>
public static class UploadInspector
{
    public const long MaxBytes = 20 * 1024 * 1024;
    private const int MaxPixels = 60_000_000, MaxEdge = 4096, ThumbnailEdge = 320;
    // A large photo needs a few hundred megabytes while decoded, so only a couple are processed at once.
    private static readonly SemaphoreSlim Decoding = new(2);

    public static async Task<CleanFile> InspectAsync(byte[] bytes, CancellationToken ct)
    {
        if (bytes.AsSpan().StartsWith("%PDF-"u8)) return new("application/pdf", bytes, null);
        if (!IsImage(bytes)) throw new DomainException("Only JPEG, PNG and WebP photos and PDF documents can be uploaded.", "File");
        await Decoding.WaitAsync(ct);
        try { return await Task.Run(() => Clean(bytes), ct); }
        finally { Decoding.Release(); }
    }

    private static bool IsImage(ReadOnlySpan<byte> b) =>
        b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        || (b.Length > 12 && b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8));

    private static CleanFile Clean(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw Damaged();
        // Checked from the header before decoding, so a tiny file cannot expand to fill memory.
        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels) throw new DomainException("The photo is larger than 60 megapixels.", "File");
        using var decoded = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success) throw Damaged();
        return new("image/jpeg", Encode(decoded, codec.EncodedOrigin, MaxEdge, 88), Encode(decoded, codec.EncodedOrigin, ThumbnailEdge, 80));
    }

    /// <summary>Applies the camera's rotation flag, because removing the metadata would otherwise leave photos sideways.</summary>
    private static byte[] Encode(SKBitmap source, SKEncodedOrigin origin, int maxEdge, int quality)
    {
        var scale = Math.Min(1f, maxEdge / (float)Math.Max(source.Width, source.Height));
        float w = Math.Max(1, MathF.Round(source.Width * scale)), h = Math.Max(1, MathF.Round(source.Height * scale));
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        using var surface = SKSurface.Create(new SKImageInfo((int)(sideways ? h : w), (int)(sideways ? w : h), SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White); // JPEG has no transparency
        canvas.Concat(origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        });
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), null);
        using var result = surface.Snapshot();
        using var encoded = result.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    private static DomainException Damaged() => new("The photo is damaged or incomplete.", "File");
}
