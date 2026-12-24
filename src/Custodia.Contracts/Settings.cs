namespace Custodia.Contracts;

/// <param name="EmailProviders">Every email provider this server supports, and the ways it can send through each.</param>
/// <param name="HasMicrosoftCertificate">The server can sign in to Microsoft 365 with its own certificate, so UseCertificate may be chosen.</param>
/// <param name="CanKeepSecrets">False when the server has no folder for its encryption key, so passwords cannot be saved.</param>
public sealed record ServerSettingsDto(bool CanKeepSecrets, EmailSettingsDto Email, StorageSettingsDto Storage, SsoSettingsDto SingleSignOn, DirectorySettingsDto Directory,
    IReadOnlyList<EmailProviderDto> EmailProviders, bool HasMicrosoftCertificate);

public sealed record DirectoryGroupDto(string Id, string Name);
/// <param name="Problem">Why nothing was changed, or null if it worked.</param>
public sealed record DirectoryRunDto(DateTimeOffset At, bool Daily, int Added, int Updated, int Left, string? Problem);
public sealed record DirectorySettingsDto(int Version, string? TenantId, string? ClientId, bool HasSecret, bool Daily, IReadOnlyList<DirectoryGroupDto> Groups, DirectoryRunDto? LastRun);
/// <param name="Secret">Blank keeps the saved one, if the directory and application are unchanged.</param>
public sealed record DirectorySettingsInput(string TenantId, string ClientId, string? Secret = null, bool Daily = false, IReadOnlyList<DirectoryGroupDto>? Groups = null);
/// <param name="Action">Add, Link (someone already in Custodia), Update, Return or Leave.</param>
/// <param name="AssetsHeld">For people who left, how many assets they still have.</param>
public sealed record DirectoryChangeDto(string Action, string Name, string? Email, int AssetsHeld);
/// <param name="Token">Send it to import exactly these changes.</param>
/// <param name="Changes">The first 200. The counts cover all of them.</param>
/// <param name="Unclear">People who match more than one person in Custodia, and are left alone.</param>
public sealed record DirectoryPreviewDto(string Token, int Found, int Add, int Link, int Update, int Return, int Leave, int LeaversWithAssets,
    IReadOnlyList<DirectoryChangeDto> Changes, IReadOnlyList<string> Unclear, IReadOnlyList<string> UnknownDepartments);
public sealed record DirectoryImportRequest(string Token);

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
/// <param name="Method">Off, Smtp, Api (the provider's own web API) or Microsoft365 (Microsoft Graph).</param>
/// <param name="Region">Where the account is, or for Postmark over SMTP, Transactional or Broadcast. It decides the host.</param>
/// <param name="Stream">Postmark's message stream. Null is its usual one.</param>
/// <param name="Domain">Mailgun's sending domain.</param>
/// <param name="ConfigurationSet">For Amazon SES's API, if one is used.</param>
/// <param name="UserName">The SMTP user name, or the access key ID for Amazon SES's API. There, null means the server's own AWS identity.</param>
/// <param name="Provider">Null when email is off. Worked out from the mail server if it was saved by an older version.</param>
public sealed record EmailSettingsDto(int Version, bool ManagedByServer, string Method, string? Host, int Port, string Security, string? UserName,
    string? TenantId, string? ClientId, bool HasSecret, string? From, string? To, int Hour, int Days, string? Provider, string? Region, string? Domain, string? Stream,
    string? ConfigurationSet, bool UseCertificate, string? ReplyTo);

/// <param name="Methods">The recommended one is first.</param>
public sealed record EmailProviderDto(string Provider, IReadOnlyList<EmailMethodDto> Methods);
/// <param name="Required">Names of the settings that must be filled in. The secret may be left out when a saved one is kept.</param>
/// <param name="Optional">Names of the other settings that apply. Anything else is ignored.</param>
/// <param name="Host">The usual mail server, if there is one.</param>
/// <param name="Regions">When not empty, choose one and leave the host out.</param>
/// <param name="Ports">The only ports that work, with the encryption each needs. The recommended one is first. Empty when any port may be used.</param>
public sealed record EmailMethodDto(string Method, IReadOnlyList<string> Required, IReadOnlyList<string> Optional, string? Host, IReadOnlyList<EmailPortDto> Ports,
    IReadOnlyList<EmailRegionDto> Regions);
public sealed record EmailPortDto(int Port, string Security);
public sealed record EmailRegionDto(string Region, string Host);

/// <param name="Provider">Left out by older apps, and then worked out from the mail server.</param>
/// <param name="Secret">The SMTP password, API key or client secret. Blank keeps the saved one, if the server and account are unchanged.</param>
/// <param name="UseCertificate">For Microsoft 365: sign in with the server's certificate. No secret is needed.</param>
/// <param name="SessionToken">Only with temporary AWS keys, and sent together with their secret.</param>
/// <param name="ReplyTo">Left out keeps the saved one, because older apps do not know it. Empty clears it.</param>
public sealed record EmailSettingsInput(string Method, string? Host = null, int? Port = null, string? Security = null, string? UserName = null,
    string? TenantId = null, string? ClientId = null, string? Secret = null, string? From = null, string? To = null, int? Hour = null, int? Days = null, string? Provider = null,
    string? Region = null, string? Domain = null, string? Stream = null, string? ConfigurationSet = null, string? SessionToken = null, bool UseCertificate = false, string? ReplyTo = null);
public sealed record EmailTestRequest(string To);
/// <param name="Delivery">Accepted. A test that fails is an error, whose <c>delivery</c> is Rejected or, if it may still have been sent, Unknown.</param>
/// <param name="MessageId">The provider's ID for the message, if it gave one.</param>
public sealed record EmailTestResult(string Delivery, string? MessageId);

/// <param name="Kind">Folder or S3.</param>
/// <param name="Older">Buckets that hold older files and are still read.</param>
public sealed record StorageSettingsDto(int Version, bool ManagedByServer, string Kind, string? Bucket, string? Region, string? Endpoint, string? Prefix,
    string? AccessKey, bool HasSecret, bool PathStyle, bool AllowHttp, IReadOnlyList<string> Older);
public sealed record StorageSettingsInput(string Kind, string? Bucket = null, string? Region = null, string? Endpoint = null, string? Prefix = null,
    string? AccessKey = null, string? SecretKey = null, bool PathStyle = true, bool AllowHttp = false);
