using System.Globalization;
using System.Net;
using System.Text;
using Custodia.Contracts;
using Custodia.Domain.Labels;

namespace Custodia.Infrastructure.Labels;

/// <summary>
/// What a QR label holds: an ID that means nothing outside this server, so a lost asset reveals no details.
/// With a public address set, an ordinary phone camera opens the customer's own web app instead.
/// </summary>
public static class LabelLinks
{
    private const string Scheme = "custodia:";
    public static string For(Guid assetId, string? publicUrl) =>
        string.IsNullOrWhiteSpace(publicUrl) ? $"{Scheme}{assetId:N}" : $"{publicUrl.TrimEnd('/')}/a/{assetId:N}";

    /// <summary>Reads only the ID. The address in a scanned code is never opened or trusted, and old addresses keep working.</summary>
    public static Guid? Read(string code)
    {
        var id = code.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) ? code[Scheme.Length..]
            : Uri.TryCreate(code, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.AbsolutePath.LastIndexOf("/a/", StringComparison.Ordinal) is >= 0 and var at
                ? url.AbsolutePath[(at + 3)..].TrimEnd('/') : null;
        return Guid.TryParseExact(id, "N", out var parsed) ? parsed : null;
    }
}

public static class LabelPrinter
{
    public static string Html(LabelTemplate t, IReadOnlyList<AssetSummary> assets, int skip, string? publicUrl)
    {
        static string Mm(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture) + "mm";
        var (pageWidth, pageHeight) = t.PageSize;
        var html = new StringBuilder($$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><title>Asset labels</title><style>
            @page { size: {{Mm(pageWidth)}} {{Mm(pageHeight)}}; margin: 0 }
            * { box-sizing: border-box } body { margin: 0; font-family: system-ui, Arial, sans-serif; color: #000; background: #fff }
            .page { position: relative; width: {{Mm(pageWidth)}}; height: {{Mm(pageHeight)}}; overflow: hidden; break-after: page } .page:last-child { break-after: auto }
            .label { position: absolute; width: {{Mm(t.Width)}}; height: {{Mm(t.Height)}}; padding: 1mm; display: flex; gap: 1mm; overflow: hidden }
            .label.tall { flex-direction: column } .qr { flex: none; height: 100%; max-width: 50%; aspect-ratio: 1 } .tall .qr { height: auto; width: 100%; max-width: none; max-height: 60% }
            .text { flex: 1; min-width: 0; display: flex; flex-direction: column; justify-content: center; font-size: {{Mm(Math.Clamp(t.Height / 10, 1.6m, 4))}}; line-height: 1.2 }
            .text div { overflow: hidden; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; overflow-wrap: anywhere } .tag { font-weight: 700; font-size: 1.35em } .bars { width: 100%; height: 40%; min-height: 4mm }
            </style></head><body>
            """);
        for (var i = 0; i < assets.Count; i++)
        {
            var slot = (i + skip) % t.PerPage;
            if (i == 0 || slot == 0) html.Append(i == 0 ? "<div class=\"page\">" : "</div><div class=\"page\">");
            decimal left = t.MarginLeft + slot % t.Columns * (t.Width + t.GapX), top = t.MarginTop + slot / t.Columns * (t.Height + t.GapY);
            var asset = assets[i];
            var tag = WebUtility.HtmlEncode(asset.Tag);
            html.Append($"<div class=\"label{(t.Height > t.Width ? " tall" : "")}\" style=\"left:{Mm(left)};top:{Mm(top)}\">");
            if (t.Code is not LabelCode.Code128) html.Append(Barcodes.Svg(Barcodes.Qr(LabelLinks.For(asset.Id, publicUrl)), "qr", $"QR code for {tag}"));
            html.Append("<div class=\"text\">");
            if (t.Heading is not null) html.Append($"<div>{WebUtility.HtmlEncode(t.Heading)}</div>");
            if (t.Code is not LabelCode.Qr) html.Append(Barcodes.Svg([Barcodes.Code128(asset.Tag)], "bars", $"Barcode for {tag}", stretch: true));
            html.Append($"<div class=\"tag\">{tag}</div>");
            foreach (var line in t.Lines.Select(l => Text(l, asset)).Where(l => !string.IsNullOrEmpty(l))) html.Append($"<div>{WebUtility.HtmlEncode(line)}</div>");
            html.Append("</div></div>");
        }
        return html.Append("</div></body></html>").ToString();
    }

    private static string? Text(string line, AssetSummary a) => Enum.Parse<LabelLine>(line) switch
    {
        LabelLine.Name => a.Name, LabelLine.SerialNumber => a.SerialNumber is { } s ? $"S/N {s}" : null, LabelLine.Category => a.Category,
        LabelLine.Location => a.Location, LabelLine.Department => a.Department, LabelLine.Model => a.Model, _ => null,
    };
}
