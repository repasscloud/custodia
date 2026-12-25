using Custodia.Contracts;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Custody;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Assets;

/// <summary>Limits a user to some departments. Null means the whole organisation.</summary>
public sealed record AssetScope(Guid OrganisationId, IReadOnlyCollection<Guid>? DepartmentIds)
{
    public static async Task<AssetScope> ForAsync(CustodiaDbContext db, Guid organisationId, Guid? departmentScope, CancellationToken ct) =>
        new(organisationId, departmentScope is { } root ? await db.SelfAndDescendantsAsync<Department>(root, ct) : null);

    public IQueryable<Asset> Apply(IQueryable<Asset> assets)
    {
        assets = assets.Where(a => a.OrganisationId == OrganisationId);
        return DepartmentIds is null ? assets : assets.Where(a => a.DepartmentId != null && DepartmentIds.Contains(a.DepartmentId.Value));
    }

    public void CheckDepartment(Guid? departmentId)
    {
        if (DepartmentIds is not null && (departmentId is null || !DepartmentIds.Contains(departmentId.Value)))
            throw new DomainException("Choose a department you manage.", "DepartmentId");
    }
}

/// <summary>
/// The single place assets are created and edited, used by the API and by bulk import so both obey the same rules.
/// Changes are tracked but not saved: the caller owns the transaction.
/// </summary>
public sealed class AssetWriter(CustodiaDbContext db, IActor actor, TimeProvider clock)
{
    private List<CustomFieldDefinition>? _definitions;
    private Dictionary<Guid, Guid?>? _categories;
    private readonly Dictionary<(Type, Guid), bool> _exists = [];
    public DateTimeOffset Now => clock.GetUtcNow();

    /// <param name="id">Only for an asset that moves here from a standalone register.</param>
    public async Task<Asset> CreateAsync(AssetInput input, AssetScope scope, CancellationToken ct, Guid? id = null)
    {
        var asset = new Asset(scope.OrganisationId, input.Tag, input.Name, input.CategoryId, input.StatusId, clock.GetUtcNow());
        if (id is { } kept) asset.KeepId(kept);
        db.Add(asset);
        await ApplyAsync(asset, input, [], scope, ct, moved: id is not null);
        return asset;
    }

    /// <summary>Call after adding categories, because the tree is read once and kept.</summary>
    public void ForgetCategories() => _categories = null;

    /// <param name="values">The asset's custom values, if already loaded; import loads them in batches.</param>
    public async Task UpdateAsync(Asset asset, AssetInput input, AssetScope scope, CancellationToken ct, List<CustomFieldValue>? values = null)
    {
        asset.Retag(input.Tag);
        asset.Rename(input.Name);
        asset.CategoryId = input.CategoryId;
        values ??= await db.CustomFieldValues.Where(v => v.AssetId == asset.Id).ToListAsync(ct);
        await ApplyAsync(asset, input, values, scope, ct);
    }

    private async Task ApplyAsync(Asset asset, AssetInput input, List<CustomFieldValue> values, AssetScope scope, CancellationToken ct, bool moved = false)
    {
        scope.CheckDepartment(input.DepartmentId);
        await MustExist<AssetCategory>(input.CategoryId, "CategoryId", "category", ct);
        await MustExist<AssetStatus>(input.StatusId, "StatusId", "status", ct);
        await MustExist<Location>(input.LocationId, "LocationId", "location", ct);
        await MustExist<Department>(input.DepartmentId, "DepartmentId", "department", ct);
        await MustExist<Person>(input.CustodianId, "CustodianId", "person", ct);
        await MustExist<Supplier>(input.SupplierId, "SupplierId", "supplier", ct);
        if (input.CustodianId != asset.CustodianId && db.Entry(asset).State != EntityState.Added) await CustodyService.RequireNotOnLoanAsync(db, [asset.Id], ct);
        await SetParent(asset, input.ParentId, scope, ct);

        asset.Describe(input.Manufacturer, input.Model, input.SerialNumber, input.Description, input.Notes);
        asset.SetPurchase(input.PurchaseDate, input.PurchasePrice, input.Currency, input.SupplierId);
        asset.Condition = ParseEnum<AssetCondition>(input.Condition ?? nameof(AssetCondition.Good), "Condition");
        (asset.LocationId, asset.DepartmentId, asset.CustodianId, asset.WarrantyExpiry) =
            (input.LocationId, input.DepartmentId, input.CustodianId, input.WarrantyExpiry);
        asset.ChangeStatus(input.StatusId, actor.Id, input.StatusReason, clock.GetUtcNow());
        // Null means "leave fields alone", so an older client cannot erase data it does not know about.
        await ApplyFields(asset, input.Fields, values, moved, ct);
    }

    private async Task ApplyFields(Asset asset, IReadOnlyDictionary<Guid, string?>? inputs, List<CustomFieldValue> values, bool moved, CancellationToken ct)
    {
        _definitions ??= await db.CustomFields.AsNoTracking().ToListAsync(ct);
        _categories ??= await db.ParentsAsync<AssetCategory>(ct);
        var categories = TreeQueries.SelfAndAncestors(_categories, asset.CategoryId).ToHashSet();
        var applicable = _definitions.Where(f => f.IsActive && (f.CategoryId is null || categories.Contains(f.CategoryId.Value))).ToDictionary(f => f.Id);

        foreach (var (id, text) in inputs ?? new Dictionary<Guid, string?>())
        {
            // An asset keeps its values when its category changes, so one that moves here can bring some from an earlier category, or from a field no longer in use.
            if (!applicable.TryGetValue(id, out var field) && (!moved || (field = _definitions.Find(f => f.Id == id)) is null))
                throw new DomainException("A custom field does not apply to this category.", $"Fields.{id}");
            var existing = values.Find(v => v.FieldId == id);
            if (string.IsNullOrWhiteSpace(text))
            {
                if (existing is null) continue;
                db.Remove(existing);
                values.Remove(existing);
            }
            else if (existing is not null) existing.Set(field, text);
            else
            {
                var value = new CustomFieldValue(asset.Id, field, text, kept: moved);
                db.Add(value);
                values.Add(value);
            }
        }

        // Required fields are checked only when fields are being edited or the asset is new; making a field
        // required later must not block a simple status change on older assets.
        if (inputs is null && db.Entry(asset).State != EntityState.Added) return;
        if (applicable.Values.FirstOrDefault(f => f.IsRequired && values.TrueForAll(v => v.FieldId != f.Id)) is { } missing)
            throw new DomainException($"{missing.Name} is required.", $"Fields.{missing.Id}");
    }

    private async Task SetParent(Asset asset, Guid? parentId, AssetScope scope, CancellationToken ct)
    {
        if (parentId == asset.ParentId) return;
        if (parentId is { } id)
        {
            if (!await scope.Apply(db.Assets).AnyAsync(a => a.Id == id, ct))
                throw new DomainException("The parent asset does not exist.", "ParentId");
            // Asset chains are short, so walking up one row at a time is cheaper than loading every asset.
            var parents = new Dictionary<Guid, Guid?>();
            for (Guid? current = id; current is { } c && !parents.ContainsKey(c); current = parents[c])
                parents[c] = await db.Assets.Where(a => a.Id == c).Select(a => a.ParentId).SingleOrDefaultAsync(ct);
            if (Hierarchy.WouldCreateCycle(asset.Id, id, p => parents.GetValueOrDefault(p)))
                throw new DomainException("An asset cannot be placed inside itself.", "ParentId");
        }
        asset.ParentId = parentId;
    }

    private async Task MustExist<T>(Guid? id, string field, string label, CancellationToken ct) where T : MutableEntity
    {
        if (id is not { } key) return;
        if (!_exists.TryGetValue((typeof(T), key), out var exists))
            _exists[(typeof(T), key)] = exists = await db.Set<T>().AnyAsync(e => e.Id == key, ct);
        if (!exists) throw new DomainException($"The {label} does not exist.", field);
    }

    public static T ParseEnum<T>(string? text, string field) where T : struct, Enum =>
        // Numbers are refused: Enum.TryParse would accept "99".
        Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) && !char.IsAsciiDigit(text![0])
            ? value
            : throw new DomainException($"{field} must be one of: {string.Join(", ", Enum.GetNames<T>())}.", field);
}
