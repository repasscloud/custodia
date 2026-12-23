using Custodia.Domain.Common;

namespace Custodia.Domain.Custody;

public sealed record KitItem(string Description, Guid? CategoryId);

/// <summary>A standard pack, such as "New office employee".</summary>
public sealed class Kit : MutableEntity
{
    public const int MaxItems = 50;
    private Kit() { }
    public Kit(Guid organisationId) => OrganisationId = organisationId;
    public string Name { get; private set; } = "";
    public List<KitItem> Items { get; private set; } = [];

    public void Update(string name, IEnumerable<KitItem> items)
    {
        Name = Guard.Required(name, "Name", 200);
        Items = items.Select(i => i with { Description = Guard.Required(i.Description, "Item", 200) }).ToList();
        if (Items.Count is 0 or > MaxItems) throw new DomainException($"A kit needs between 1 and {MaxItems} items.", "Items");
    }
}

public enum ChecklistKind { Onboarding, Return }
public enum ChecklistStatus { Open, Completed, Cancelled }

public sealed class Checklist : MutableEntity
{
    private readonly List<ChecklistItem> _items = [];
    private Checklist() { }

    public Checklist(Guid organisationId, ChecklistKind kind, Guid personId, string title, DateOnly? due)
    {
        (OrganisationId, Kind, PersonId, Due) = (organisationId, kind, personId, due);
        Title = Guard.Required(title, "Title", 200);
    }

    public ChecklistKind Kind { get; private set; }
    public ChecklistStatus Status { get; private set; }
    public Guid PersonId { get; private set; }
    public string Title { get; private set; } = "";
    public DateOnly? Due { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public IReadOnlyList<ChecklistItem> Items => _items;

    public ChecklistItem Add(string description, Guid? categoryId, Guid? assetId)
    {
        RequireOpen();
        var item = new ChecklistItem(Id, _items.Count, description, categoryId, assetId);
        _items.Add(item);
        return item;
    }

    public void RequireOpen()
    {
        if (Status != ChecklistStatus.Open) throw new DomainException("This checklist is closed.");
    }

    public void Complete(DateTimeOffset now)
    {
        RequireOpen();
        var open = _items.Count(i => !i.IsClosed);
        if (open > 0) throw new DomainException($"{open} item(s) are still open. Finish or skip them first.");
        (Status, ClosedAt) = (ChecklistStatus.Completed, now);
    }

    public void Cancel(DateTimeOffset now)
    {
        RequireOpen();
        (Status, ClosedAt) = (ChecklistStatus.Cancelled, now);
    }
}

public sealed class ChecklistItem : Entity
{
    private ChecklistItem() { }

    public ChecklistItem(Guid checklistId, int position, string description, Guid? categoryId, Guid? assetId)
    {
        (ChecklistId, Position, CategoryId, AssetId) = (checklistId, position, categoryId, assetId);
        Description = Guard.Required(description, "Item", 200);
    }

    public Guid ChecklistId { get; private set; }
    public int Position { get; private set; }
    public string Description { get; private set; } = "";
    public Guid? CategoryId { get; private set; }
    /// <summary>The asset handed over or due back. Blank for things like "Building access".</summary>
    public Guid? AssetId { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }
    public Guid? DoneBy { get; private set; }
    /// <summary>Why the item was not needed or not returned. A skipped item is closed but not done.</summary>
    public string? SkipReason { get; private set; }
    public bool IsClosed => DoneAt is not null || SkipReason is not null;

    public void Done(Guid? assetId, Guid? by, DateTimeOffset now)
    {
        if (IsClosed) throw new DomainException("This item is already closed.");
        (AssetId, DoneBy, DoneAt) = (assetId ?? AssetId, by, now);
    }

    public void Skip(string? reason, Guid? by)
    {
        if (IsClosed) throw new DomainException("This item is already closed.");
        (SkipReason, DoneBy) = (Guard.Required(reason, "Reason", 500), by);
    }
}
