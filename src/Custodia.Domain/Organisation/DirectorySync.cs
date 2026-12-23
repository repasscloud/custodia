using Custodia.Domain.Common;

namespace Custodia.Domain.Organisation;

/// <summary>One import of people from the customer's directory, so administrators can see that it ran and what it did.</summary>
public sealed class DirectorySync : Entity
{
    private DirectorySync() { }
    public DirectorySync(Guid organisationId, DateTimeOffset startedAt, DateOnly? day) => (OrganisationId, StartedAt, Day) = (organisationId, startedAt, day);

    public Guid OrganisationId { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    /// <summary>Set for the daily run only, and unique, so several servers share one run a day.</summary>
    public DateOnly? Day { get; private set; }
    public int Added { get; private set; }
    public int Updated { get; private set; }
    public int Left { get; private set; }
    public string? Problem { get; private set; }

    public void Succeeded(int added, int updated, int left) => (Added, Updated, Left, Problem) = (added, updated, left, null);
    public void Failed(string problem) => Problem = problem.Length <= 500 ? problem : problem[..500];
}
