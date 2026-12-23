using Custodia.Domain.Common;

namespace Custodia.Domain.Assets;

public sealed class Asset : MutableEntity
{
    private readonly List<AssetStatusChange> _statusHistory = [];
    private Asset() { }

    public Asset(Guid organisationId, string tag, string name, Guid categoryId, Guid statusId, DateTimeOffset now)
    {
        OrganisationId = organisationId;
        CategoryId = categoryId;
        StatusId = statusId;
        CreatedAt = now;
        Retag(tag);
        Rename(name);
    }

    public string Tag { get; private set; } = "";
    public string NormalisedTag { get; private set; } = "";
    public string Name { get; private set; } = "";
    public Guid CategoryId { get; set; }
    public Guid StatusId { get; private set; }
    public AssetCondition Condition { get; set; } = AssetCondition.Good;
    public string? Manufacturer { get; private set; }
    public string? Model { get; private set; }
    public string? SerialNumber { get; private set; }
    public string? Description { get; private set; }
    public string? Notes { get; private set; }
    public Guid? LocationId { get; set; }
    public Guid? DepartmentId { get; set; }
    /// <summary>The current holder. A person record, not a login or a licensed seat.</summary>
    public Guid? CustodianId { get; set; }
    /// <summary>Set through a use case that checks <see cref="Hierarchy.WouldCreateCycle"/>.</summary>
    public Guid? ParentId { get; set; }
    public DateOnly? PurchaseDate { get; private set; }
    public decimal? PurchasePrice { get; private set; }
    public string? Currency { get; private set; }
    public Guid? SupplierId { get; private set; }
    public DateOnly? WarrantyExpiry { get; set; }
    public DateTimeOffset? ArchivedAt { get; private set; }
    public IReadOnlyList<AssetStatusChange> StatusHistory => _statusHistory;

    public void Retag(string tag)
    {
        Tag = Guard.Required(tag, "Asset tag", 64);
        NormalisedTag = Guard.Normalise(Tag);
    }

    public void Rename(string name) => Name = Guard.Required(name, "Name", 200);

    public void Describe(string? manufacturer, string? model, string? serialNumber, string? description, string? notes)
    {
        Manufacturer = Guard.Optional(manufacturer, "Manufacturer", 200);
        Model = Guard.Optional(model, "Model", 200);
        SerialNumber = Guard.Optional(serialNumber, "Serial number", 200);
        Description = Guard.Optional(description, "Description", 2000);
        Notes = Guard.Optional(notes, "Notes", 4000);
    }

    /// <summary>Descriptive only: Custodia keeps no ledger and calculates no depreciation.</summary>
    public void SetPurchase(DateOnly? date, decimal? price, string? currency, Guid? supplierId)
    {
        if (price < 0) throw new DomainException("Purchase price cannot be negative.", "Purchase price");
        Currency = price is null && string.IsNullOrWhiteSpace(currency) ? null : Guard.Currency(currency, "Currency");
        PurchaseDate = date;
        PurchasePrice = price;
        SupplierId = supplierId;
    }

    public void ChangeStatus(Guid statusId, Guid? actorId, string? reason, DateTimeOffset now)
    {
        if (statusId == StatusId) return;
        _statusHistory.Add(new AssetStatusChange(Id, StatusId, statusId, actorId, Guard.Optional(reason, "Reason", 500), now));
        StatusId = statusId;
    }

    /// <summary>Assets are archived rather than deleted so their history survives.</summary>
    public void Archive(DateTimeOffset now) => ArchivedAt ??= now;
    public void Restore() => ArchivedAt = null;
}

public enum AssetCondition { New, Good, Fair, Poor, Broken }

public sealed class AssetStatusChange : Entity
{
    private AssetStatusChange() { }

    public AssetStatusChange(Guid assetId, Guid from, Guid to, Guid? actorId, string? reason, DateTimeOffset at) =>
        (AssetId, FromStatusId, ToStatusId, ActorId, Reason, At) = (assetId, from, to, actorId, reason, at);

    public Guid AssetId { get; private set; }
    public Guid FromStatusId { get; private set; }
    public Guid ToStatusId { get; private set; }
    public Guid? ActorId { get; private set; }
    public string? Reason { get; private set; }
    public DateTimeOffset At { get; private set; }
}
