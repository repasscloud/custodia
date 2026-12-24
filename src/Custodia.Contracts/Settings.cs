namespace Custodia.Contracts;

/// <param name="CanKeepSecrets">False when the server has no folder for its encryption key, so passwords cannot be saved.</param>
public sealed record ServerSettingsDto(bool CanKeepSecrets, EmailSettingsDto Email, StorageSettingsDto Storage, SsoSettingsDto SingleSignOn);

/// <param name="Group">Exactly what the provider sends: an object ID from Entra ID, usually a name from Okta.</param>
/// <param name="DepartmentId">Limits the group to one department and those below it.</param>
public sealed record SsoGroupDto(string Group, string? Name, Guid RoleId, Guid? DepartmentId);
/// <param name="RedirectUrl">Register this with the provider.</param>
/// <param name="Groups">In order: the first one that someone belongs to decides their role.</param>
public sealed record SsoSettingsDto(int Version, bool Enabled, string? Name, string? Authority, string? ClientId, bool HasSecret, string Scopes, string GroupsClaim,
    string? PublicUrl, string? RedirectUrl, int SessionHours, IReadOnlyList<SsoGroupDto> Groups);
/// <param name="Secret">Blank keeps the saved one, if the provider and client ID are unchanged.</param>
public sealed record SsoSettingsInput(bool Enabled, string Name, string Authority, string ClientId, string PublicUrl, string? Secret = null, string? Scopes = null,
    string? GroupsClaim = null, int? SessionHours = null, IReadOnlyList<SsoGroupDto>? Groups = null);

/// <param name="Version">Send it back in If-Match. 0 when nothing has been saved.</param>
/// <param name="ManagedByServer">Set in the server's environment, so it cannot be changed here.</param>
/// <param name="Method">Off, Smtp or Microsoft365.</param>
public sealed record EmailSettingsDto(int Version, bool ManagedByServer, string Method, string? Host, int Port, string Security, string? UserName,
    string? TenantId, string? ClientId, bool HasSecret, string? From, string? To, int Hour, int Days);

/// <param name="Secret">The SMTP password or client secret. Blank keeps the saved one, if the server and account are unchanged.</param>
public sealed record EmailSettingsInput(string Method, string? Host = null, int? Port = null, string? Security = null, string? UserName = null,
    string? TenantId = null, string? ClientId = null, string? Secret = null, string? From = null, string? To = null, int? Hour = null, int? Days = null);
public sealed record EmailTestRequest(string To);

/// <param name="Kind">Folder or S3.</param>
/// <param name="Older">Buckets that hold older files and are still read.</param>
public sealed record StorageSettingsDto(int Version, bool ManagedByServer, string Kind, string? Bucket, string? Region, string? Endpoint, string? Prefix,
    string? AccessKey, bool HasSecret, bool PathStyle, bool AllowHttp, IReadOnlyList<string> Older);
public sealed record StorageSettingsInput(string Kind, string? Bucket = null, string? Region = null, string? Endpoint = null, string? Prefix = null,
    string? AccessKey = null, string? SecretKey = null, bool PathStyle = true, bool AllowHttp = false);
