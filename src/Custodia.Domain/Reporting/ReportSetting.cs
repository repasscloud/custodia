using Custodia.Domain.Common;

namespace Custodia.Domain.Reporting;

/// <summary>
/// Whether a report may run. Approval is tied to the exact content that was reviewed, so a file changed on
/// disk afterwards stops running until an administrator enables it again.
/// </summary>
public sealed class ReportSetting : MutableEntity
{
    private ReportSetting() { }
    public ReportSetting(Guid organisationId, string slug) => (OrganisationId, Slug) = (organisationId, slug);
    public string Slug { get; private set; } = "";
    public bool IsEnabled { get; private set; }
    public string ContentHash { get; private set; } = "";
    public void Set(bool enabled, string contentHash) => (IsEnabled, ContentHash) = (enabled, contentHash);
}
