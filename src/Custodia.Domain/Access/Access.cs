using Custodia.Domain.Common;

namespace Custodia.Domain.Access;

/// <summary>A login. Separate from Person: most people who hold assets never sign in.</summary>
public sealed class User : MutableEntity
{
    private User() { }

    public User(Guid organisationId, string userName, string displayName, string passwordHash)
    {
        OrganisationId = organisationId;
        UserName = Guard.Required(userName, "User name", 100);
        NormalisedUserName = Guard.Normalise(UserName);
        DisplayName = Guard.Required(displayName, "Display name", 200);
        PasswordHash = passwordHash;
    }

    /// <summary>An account from the sign-in provider. It has no password, and its role comes from the provider's groups.</summary>
    public static User FromProvider(Guid organisationId, string userName, string displayName, string issuer, string id) =>
        new(organisationId, userName, displayName, "") { ExternalIssuer = issuer, ExternalId = id };

    public string UserName { get; private set; } = "";
    public string NormalisedUserName { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public string PasswordHash { get; private set; } = "";
    public string? ExternalIssuer { get; private set; }
    /// <summary>The provider's permanent ID. Accounts are never matched by name or email.</summary>
    public string? ExternalId { get; private set; }
    public bool IsExternal => ExternalId is not null;
    public Guid RoleId { get; set; }
    /// <summary>When set, the user only sees and changes this department and those below it.</summary>
    public Guid? DepartmentScopeId { get; set; }
    public bool IsActive { get; set; } = true;
    public int FailedSignIns { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }

    public void Rename(string displayName) => DisplayName = Guard.Required(displayName, "Display name", 200);
    public void SetPasswordHash(string hash) => PasswordHash = hash;
    public bool IsLocked(DateTimeOffset now) => LockedUntil > now;

    public void RecordFailedSignIn(DateTimeOffset now, int maxAttempts, TimeSpan lockFor)
    {
        if (++FailedSignIns < maxAttempts) return;
        LockedUntil = now + lockFor;
        FailedSignIns = 0;
    }

    public void RecordSuccessfulSignIn() => (FailedSignIns, LockedUntil) = (0, null);
}

public sealed class Role : MutableEntity
{
    private Role() { }

    public Role(Guid organisationId, string name, IEnumerable<string> permissions, bool isBuiltIn = false)
    {
        OrganisationId = organisationId;
        IsBuiltIn = isBuiltIn;
        Name = Guard.Required(name, "Role name", 100);
        SetPermissions(permissions);
    }

    public string Name { get; private set; } = "";
    public bool IsBuiltIn { get; private set; }
    public List<string> Permissions { get; private set; } = [];

    public void SetPermissions(IEnumerable<string> permissions)
    {
        var wanted = permissions.Distinct().Order(StringComparer.Ordinal).ToList();
        if (wanted.Find(p => !Access.Permissions.All.Contains(p)) is { } unknown)
            throw new DomainException($"Unknown permission '{unknown}'.", "Permissions");
        if (wanted.Count == 0) throw new DomainException("Choose at least one permission.", "Permissions");
        Permissions = wanted;
    }

    /// <summary>The roles that come with Custodia stay as documented. Copy one to change it.</summary>
    public void RequireCustom()
    {
        if (IsBuiltIn) throw new DomainException("This role comes with Custodia, so it cannot be changed or deleted. Add a role of your own instead.");
    }

    public void Change(string name, IEnumerable<string> permissions)
    {
        RequireCustom();
        Name = Guard.Required(name, "Role name", 100);
        SetPermissions(permissions);
    }
}

public static class Permissions
{
    public const string AssetsRead = "assets.read", AssetsWrite = "assets.write", AssetsArchive = "assets.archive",
        AssetsAssign = "assets.assign", AttachmentsWrite = "attachments.write", AssetsImport = "assets.import", StructureRead = "structure.read",
        StructureWrite = "structure.write", FieldsWrite = "fields.write", MaintenanceWrite = "maintenance.write",
        StocktakeRun = "stocktake.run", StocktakeApprove = "stocktake.approve", ReportsRun = "reports.run",
        ReportsManage = "reports.manage", AuditRead = "audit.read", UsersManage = "users.manage",
        SystemManage = "system.manage";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        AssetsRead, AssetsWrite, AssetsArchive, AssetsAssign, AttachmentsWrite, AssetsImport, StructureRead, StructureWrite, FieldsWrite,
        MaintenanceWrite, StocktakeRun, StocktakeApprove, ReportsRun, ReportsManage, AuditRead, UsersManage, SystemManage,
    };
}

public static class DefaultRoles
{
    public const string SystemAdministrator = "System Administrator";
    private static readonly string[] Viewer = [Permissions.AssetsRead, Permissions.StructureRead, Permissions.ReportsRun];

    public static readonly IReadOnlyList<(string Name, string[] Permissions)> All =
    [
        (SystemAdministrator, [.. Permissions.All]),
        ("Asset Administrator", [.. Permissions.All.Except([Permissions.UsersManage, Permissions.SystemManage])]),
        ("Asset Manager", [.. Viewer, Permissions.AssetsWrite, Permissions.AssetsAssign, Permissions.AttachmentsWrite, Permissions.AssetsImport,
            Permissions.MaintenanceWrite, Permissions.StocktakeRun]),
        ("Department Manager", [.. Viewer, Permissions.AssetsWrite, Permissions.AssetsAssign, Permissions.AttachmentsWrite]),
        ("Maintenance Officer", [.. Viewer, Permissions.MaintenanceWrite, Permissions.AttachmentsWrite]),
        ("Stocktake Officer", [.. Viewer, Permissions.StocktakeRun, Permissions.AttachmentsWrite]),
        ("Standard User", [Permissions.AssetsRead, Permissions.StructureRead, Permissions.AssetsAssign]),
        ("Read-only User", Viewer),
    ];
}

/// <summary>A signed-in device. Only a hash of its token is stored, so a database leak does not leak sessions.</summary>
public sealed class UserSession : Entity
{
    private UserSession() { }

    public UserSession(Guid userId, string tokenHash, string deviceName, DateTimeOffset now, DateTimeOffset expiresAt) =>
        (UserId, TokenHash, DeviceName, CreatedAt, LastSeenAt, ExpiresAt) =
            (userId, tokenHash, Guard.Required(deviceName, "Device name", 200), now, now, expiresAt);

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = "";
    public string DeviceName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; private set; }
}
