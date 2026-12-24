using Custodia.Domain.Common;

namespace Custodia.Domain.Organisation;

public sealed class Organisation : Entity
{
    private Organisation() { }
    public Organisation(string name) => Name = Guard.Required(name, "Organisation name", 200);
    public string Name { get; private set; } = "";
    /// <summary>Has no meaning of its own. Updating it locks the row while a seat is allocated.</summary>
    public int SeatLock { get; private set; }
}

/// <summary>Shared shape of records that are little more than a name, optionally in a tree.</summary>
public abstract class NamedNode : MutableEntity
{
    protected NamedNode() { }

    protected NamedNode(Guid organisationId, string name, Guid? parentId)
    {
        OrganisationId = organisationId;
        ParentId = parentId;
        Rename(name);
    }

    public string Name { get; private set; } = "";
    public Guid? ParentId { get; set; }
    public bool IsActive { get; set; } = true;
    public void Rename(string name) => Name = Guard.Required(name, "Name", 200);
}

public enum LocationKind { Site, Building, Floor, Room, Storage, Transit, Other }

public sealed class Location : NamedNode
{
    private Location() { }
    public Location(Guid organisationId, string name, LocationKind kind, Guid? parentId = null)
        : base(organisationId, name, parentId) => Kind = kind;
    public LocationKind Kind { get; set; }
}

/// <summary>Departments are separate from locations: one department can span many sites.</summary>
public sealed class Department : NamedNode
{
    private Department() { }
    public Department(Guid organisationId, string name, Guid? parentId = null) : base(organisationId, name, parentId) { }
}

/// <summary>A child category is a subcategory; there is no separate concept.</summary>
public sealed class AssetCategory : NamedNode
{
    private AssetCategory() { }
    public AssetCategory(Guid organisationId, string name, Guid? parentId = null) : base(organisationId, name, parentId) { }
}

public sealed class Supplier : NamedNode
{
    private Supplier() { }
    public Supplier(Guid organisationId, string name) : base(organisationId, name, null) { }
}

/// <summary>Someone who can hold assets. Creating people never creates logins or uses licensed seats.</summary>
public sealed class Person : MutableEntity
{
    private Person() { }

    public Person(Guid organisationId, string name)
    {
        OrganisationId = organisationId;
        Update(name, null, null, null);
    }

    public string Name { get; private set; } = "";
    public string? Email { get; private set; }
    /// <summary>The customer's own employee or student number.</summary>
    public string? ExternalId { get; private set; }
    /// <summary>The directory's permanent ID, for people imported from it.</summary>
    public string? DirectoryId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public bool IsActive { get; set; } = true;

    public void Update(string name, string? email, string? externalId, Guid? departmentId)
    {
        Name = Guard.Required(name, "Name", 200);
        Email = Guard.Optional(email, "Email", 320);
        ExternalId = Guard.Optional(externalId, "External ID", 100);
        DepartmentId = departmentId;
    }

    public void LinkToDirectory(string id) => DirectoryId = Guard.Required(id, "Directory ID", 100);
}
