namespace Custodia.Contracts;

/// <summary>Active is true when the person has used the app since the last heartbeat.</summary>
public sealed record HeartbeatRequest(bool Active);
public sealed record HeartbeatResponse(bool HasSeat, int NextInSeconds);
public sealed record LicenceDto(bool IsValid, string? Problem, string? Organisation, string? Edition, int? MaxConcurrentUsers,
    DateTimeOffset? ExpiresAt, bool IsDemoBuild, int SeatsInUse);
public sealed record SeatDto(Guid UserId, string DisplayName, DateTimeOffset TakenAt, DateTimeOffset LastActivityAt);
