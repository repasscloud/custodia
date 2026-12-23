using Custodia.Contracts;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Labels;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Assets;

/// <summary>Turns whatever a camera or barcode reader sees into assets the user may see. Shared by lookup and stocktakes.</summary>
public sealed class ScanLookup(AssetReader reader)
{
    private const int MaxSerialMatches = 20;

    public async Task<(string? MatchedBy, List<AssetSummary> Assets)> FindAsync(string code, IQueryable<Asset> visible, CancellationToken ct)
    {
        code = Guard.Required(code, "Code", 500);
        if (LabelLinks.Read(code) is { } id) return await Match("Label", visible.Where(a => a.Id == id));
        var normalised = Guard.Normalise(code);
        var (by, found) = await Match("Tag", visible.Where(a => a.NormalisedTag == normalised));
        // Makers' own barcodes usually hold the serial number, so those work without printing a label.
        return found.Count > 0 ? (by, found)
            : await Match("SerialNumber", visible.Where(a => a.SerialNumber != null && a.SerialNumber.ToUpper() == normalised));

        async Task<(string?, List<AssetSummary>)> Match(string how, IQueryable<Asset> assets)
        {
            var list = await reader.Summaries(assets.OrderBy(a => a.NormalisedTag).Take(MaxSerialMatches)).ToListAsync(ct);
            return (list.Count > 0 ? how : null, list);
        }
    }
}
