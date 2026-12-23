using Custodia.Domain.Common;

namespace Custodia.Domain.Settings;

/// <summary>One group of settings an administrator saved in the app, such as email. The secret is kept apart so it is never audited or shown.</summary>
public sealed class ServerSetting : MutableEntity
{
    private ServerSetting() { }
    public ServerSetting(Guid organisationId, string name) => (OrganisationId, Name) = (organisationId, name);

    public string Name { get; private set; } = "";
    /// <summary>JSON without any secret.</summary>
    public string Values { get; set; } = "{}";
    /// <summary>Encrypted with the key in the server's key folder.</summary>
    public string? Secret { get; set; }
}
