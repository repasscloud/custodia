using Custodia.Domain.Common;

namespace Custodia.Domain.Audit;

/// <summary>Append-only. There is deliberately no method that changes an event after it is created.</summary>
public sealed class AuditEvent : Entity
{
    private AuditEvent() { }

    public AuditEvent(Guid organisationId, DateTimeOffset at, Guid? actorId, string actorName, string action,
        string recordType, Guid recordId, string? changesJson, string? source)
    {
        OrganisationId = organisationId;
        At = at;
        ActorId = actorId;
        ActorName = actorName;
        Action = action;
        RecordType = recordType;
        RecordId = recordId;
        ChangesJson = changesJson;
        Source = source;
    }

    public Guid OrganisationId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public Guid? ActorId { get; private set; }
    /// <summary>Copied so the history stays readable after a user is renamed or removed.</summary>
    public string ActorName { get; private set; } = "";
    public string Action { get; private set; } = "";
    public string RecordType { get; private set; } = "";
    public Guid RecordId { get; private set; }
    public string? ChangesJson { get; private set; }
    public string? Source { get; private set; }
}
