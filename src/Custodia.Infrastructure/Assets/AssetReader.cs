using Custodia.Contracts;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Assets;

public sealed record AssetQuery(
    string? Search = null, Guid? StatusId = null, Guid? CategoryId = null, Guid? LocationId = null, Guid? DepartmentId = null,
    Guid? CustodianId = null, string? Condition = null, bool Archived = false, DateOnly? WarrantyBefore = null,
    IReadOnlyDictionary<Guid, string>? Fields = null, string Sort = "tag", bool Descending = false, int Page = 1, int PageSize = 50);

public sealed class AssetReader(CustodiaDbContext db)
{
    public const int MaxPageSize = 200;

    public async Task<Page<AssetSummary>> SearchAsync(AssetQuery query, AssetScope scope, CancellationToken ct)
    {
        var (page, size) = (Math.Max(1, query.Page), Math.Clamp(query.PageSize, 1, MaxPageSize));
        var matches = await FilterAsync(query, scope, ct);
        var total = await matches.CountAsync(ct);
        var ordered = Sort(matches, query.Sort, query.Descending);
        return new(await Summaries(ordered.Skip((page - 1) * size).Take(size)).ToListAsync(ct), total, page, size);
    }

    public async Task<IQueryable<Asset>> FilterAsync(AssetQuery query, AssetScope scope, CancellationToken ct)
    {
        var assets = scope.Apply(db.Assets.AsNoTracking());
        assets = query.Archived ? assets.Where(a => a.ArchivedAt != null) : assets.Where(a => a.ArchivedAt == null);
        if (query.StatusId is { } status) assets = assets.Where(a => a.StatusId == status);
        if (query.CustodianId is { } person) assets = assets.Where(a => a.CustodianId == person);
        if (query.WarrantyBefore is { } date) assets = assets.Where(a => a.WarrantyExpiry != null && a.WarrantyExpiry <= date);
        if (query.Condition is not null)
        {
            var condition = AssetWriter.ParseEnum<AssetCondition>(query.Condition, "Condition");
            assets = assets.Where(a => a.Condition == condition);
        }
        // Choosing a building includes its rooms, and a category includes its subcategories.
        if (query.CategoryId is { } category)
        {
            var ids = await db.SelfAndDescendantsAsync<AssetCategory>(category, ct);
            assets = assets.Where(a => ids.Contains(a.CategoryId));
        }
        if (query.LocationId is { } location)
        {
            var ids = await db.SelfAndDescendantsAsync<Location>(location, ct);
            assets = assets.Where(a => a.LocationId != null && ids.Contains(a.LocationId.Value));
        }
        if (query.DepartmentId is { } department)
        {
            var ids = await db.SelfAndDescendantsAsync<Department>(department, ct);
            assets = assets.Where(a => a.DepartmentId != null && ids.Contains(a.DepartmentId.Value));
        }
        foreach (var (fieldId, text) in query.Fields ?? new Dictionary<Guid, string>())
        {
            var field = await db.CustomFields.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fieldId && f.IsFilterable, ct)
                ?? throw new DomainException("That custom field cannot be filtered.", "Fields");
            // Multi-select matches one chosen option; every other type matches its canonical text.
            if (field.Type == CustomFieldType.MultiSelect)
                assets = assets.Where(a => db.CustomFieldValues.Any(v => v.AssetId == a.Id && v.FieldId == fieldId && ("; " + v.Display + ";").Contains("; " + text + ";")));
            else
            {
                var display = field.Parse(text).Display;
                assets = assets.Where(a => db.CustomFieldValues.Any(v => v.AssetId == a.Id && v.FieldId == fieldId && v.Display == display));
            }
        }
        foreach (var w in SearchWords.Of(query.Search))
        {
            // ToUpper makes matching case-insensitive on every database, whatever its collation.
            assets = assets.Where(a =>
                a.NormalisedTag.Contains(w) || a.Name.ToUpper().Contains(w) ||
                (a.SerialNumber != null && a.SerialNumber.ToUpper().Contains(w)) ||
                (a.Manufacturer != null && a.Manufacturer.ToUpper().Contains(w)) ||
                (a.Model != null && a.Model.ToUpper().Contains(w)) ||
                db.Locations.Any(l => l.Id == a.LocationId && l.Name.ToUpper().Contains(w)) ||
                db.People.Any(p => p.Id == a.CustodianId && p.Name.ToUpper().Contains(w)) ||
                db.CustomFieldValues.Any(v => v.AssetId == a.Id && v.Display.ToUpper().Contains(w) &&
                    db.CustomFields.Any(f => f.Id == v.FieldId && f.IsSearchable && f.IsActive)));
        }
        return assets;
    }

    private IOrderedQueryable<Asset> Sort(IQueryable<Asset> assets, string sort, bool descending)
    {
        IOrderedQueryable<Asset> By<TKey>(System.Linq.Expressions.Expression<Func<Asset, TKey>> key) =>
            descending ? assets.OrderByDescending(key) : assets.OrderBy(key);
        var ordered = sort.ToLowerInvariant() switch
        {
            "tag" => By(a => a.NormalisedTag),
            "name" => By(a => a.Name),
            "updated" => By(a => a.UpdatedAt),
            "warranty" => By(a => a.WarrantyExpiry),
            "status" => By(a => db.AssetStatuses.Where(s => s.Id == a.StatusId).Select(s => s.SortOrder).First()),
            "category" => By(a => db.AssetCategories.Where(c => c.Id == a.CategoryId).Select(c => c.Name).First()),
            "location" => By(a => db.Locations.Where(l => l.Id == a.LocationId).Select(l => l.Name).FirstOrDefault()),
            "custodian" => By(a => db.People.Where(p => p.Id == a.CustodianId).Select(p => p.Name).FirstOrDefault()),
            _ => throw new DomainException("Assets cannot be sorted by that column.", "Sort"),
        };
        // The ID breaks ties, otherwise rows could repeat or vanish between pages.
        return ordered.ThenBy(a => a.Id);
    }

    public IQueryable<AssetSummary> Summaries(IQueryable<Asset> assets) => assets.Select(a => new AssetSummary(
        a.Id, a.Version, a.Tag, a.Name, a.CategoryId,
        db.AssetCategories.Where(c => c.Id == a.CategoryId).Select(c => c.Name).First(), a.StatusId,
        db.AssetStatuses.Where(s => s.Id == a.StatusId).Select(s => s.Name).First(),
        db.AssetStatuses.Where(s => s.Id == a.StatusId).Select(s => s.Kind).First().ToString(),
        a.Condition.ToString(), a.Manufacturer, a.Model, a.SerialNumber, a.LocationId,
        db.Locations.Where(l => l.Id == a.LocationId).Select(l => l.Name).FirstOrDefault(), a.DepartmentId,
        db.Departments.Where(d => d.Id == a.DepartmentId).Select(d => d.Name).FirstOrDefault(), a.CustodianId,
        db.People.Where(p => p.Id == a.CustodianId).Select(p => p.Name).FirstOrDefault(),
        a.WarrantyExpiry, a.UpdatedAt, a.ArchivedAt != null,
        db.Attachments.Where(p => p.AssetId == a.Id && p.HasThumbnail).OrderByDescending(p => p.IsMain).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => (Guid?)p.Id).FirstOrDefault()));

    public async Task<AssetDetail?> FindAsync(Guid id, AssetScope scope, CancellationToken ct)
    {
        var visible = scope.Apply(db.Assets.AsNoTracking());
        var asset = await visible.SingleOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;
        var fields = await (from v in db.CustomFieldValues join f in db.CustomFields on v.FieldId equals f.Id
                            where v.AssetId == id && f.IsActive orderby f.SortOrder, f.Name
                            select new AssetFieldValue(f.Id, f.Name, f.Type.ToString(), v.Display)).ToListAsync(ct);
        return new AssetDetail(
            await Summaries(visible.Where(a => a.Id == id)).SingleAsync(ct), asset.Description, asset.Notes, asset.ParentId,
            asset.PurchaseDate, asset.PurchasePrice, asset.Currency, asset.SupplierId,
            await db.Suppliers.Where(s => s.Id == asset.SupplierId).Select(s => s.Name).SingleOrDefaultAsync(ct), asset.CreatedAt,
            fields, await Summaries(visible.Where(a => a.ParentId == id).OrderBy(a => a.NormalisedTag)).ToListAsync(ct));
    }
}
