namespace Custodia.Domain.Licensing;

/// <summary>One person using Custodia now. The user ID is the key, so a person can never hold two. See ADR 0002.</summary>
public sealed class Seat
{
    public Guid UserId { get; init; }
    public Guid OrganisationId { get; init; }
    public DateTimeOffset TakenAt { get; init; }
    public DateTimeOffset LastHeartbeatAt { get; set; }
    public DateTimeOffset LastActivityAt { get; set; }
}
