using Custodia.Domain.Common;

namespace Custodia.Domain.Assets;

/// <summary>What a status means to the software. Customers rename and add statuses; behaviour keys off this instead.</summary>
public enum StatusKind { Incoming, Available, Reserved, Assigned, OnLoan, InTransit, OutOfService, Lost, Retired }

public sealed class AssetStatus : MutableEntity
{
    private AssetStatus() { }

    public AssetStatus(Guid organisationId, string name, StatusKind kind, int sortOrder)
    {
        OrganisationId = organisationId;
        Kind = kind;
        SortOrder = sortOrder;
        Rename(name);
    }

    public string Name { get; private set; } = "";
    public string NormalisedName { get; private set; } = "";
    public StatusKind Kind { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public void Rename(string name)
    {
        Name = Guard.Required(name, "Status name", 100);
        NormalisedName = Guard.Normalise(Name);
    }
}

public static class DefaultStatuses
{
    public static readonly IReadOnlyList<(string Name, StatusKind Kind)> All =
    [
        ("Ordered", StatusKind.Incoming), ("Received", StatusKind.Incoming), ("Available", StatusKind.Available),
        ("Reserved", StatusKind.Reserved), ("Assigned", StatusKind.Assigned), ("On loan", StatusKind.OnLoan),
        ("In transit", StatusKind.InTransit), ("Under maintenance", StatusKind.OutOfService),
        ("Under repair", StatusKind.OutOfService), ("Damaged", StatusKind.OutOfService),
        ("Missing", StatusKind.Lost), ("Stolen", StatusKind.Lost), ("Retired", StatusKind.Retired),
        ("Disposed", StatusKind.Retired), ("Sold", StatusKind.Retired),
    ];
}
