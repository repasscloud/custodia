using Custodia.Domain.Licensing;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Licensing;

/// <summary>Seat time limits. Values outside the bounds are clamped so a typo cannot disable licensing or eject everyone.</summary>
public sealed record SeatLimits(int HeartbeatMinutes, int IdleMinutes)
{
    public static SeatLimits From(int heartbeatMinutes, int idleMinutes) =>
        new(Math.Clamp(heartbeatMinutes, 2, 30), Math.Clamp(idleMinutes, 5, 240));
}

public enum SeatResult { Held, Full }

/// <summary>
/// Allocates concurrent seats. Every comparison uses DateTimeOffset.UtcNow inside a query, which EF translates
/// to the database clock, so API servers with drifting clocks still agree. AddMinutes and AddSeconds are used
/// because SQL Server cannot translate subtracting a TimeSpan.
/// </summary>
public sealed class SeatService(CustodiaDbContext db, SeatLimits limits)
{
    private const int WriteIntervalSeconds = 30;

    private IQueryable<Seat> Live() => db.Seats.Where(s =>
        s.LastHeartbeatAt > DateTimeOffset.UtcNow.AddMinutes(-limits.HeartbeatMinutes) && s.LastActivityAt > DateTimeOffset.UtcNow.AddMinutes(-limits.IdleMinutes));

    /// <summary>Records activity, taking a seat if the person does not hold one. Null means unlimited.</summary>
    public async Task<SeatResult> UseAsync(Guid organisationId, Guid userId, int? maximum, CancellationToken ct)
    {
        // Most requests end here with one read. Writing on every request would be needless load.
        if (await Live().AnyAsync(s => s.UserId == userId && s.LastActivityAt > DateTimeOffset.UtcNow.AddSeconds(-WriteIntervalSeconds), ct)) return SeatResult.Held;
        if (await Live().Where(s => s.UserId == userId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastActivityAt, _ => DateTimeOffset.UtcNow)
                .SetProperty(x => x.LastHeartbeatAt, _ => DateTimeOffset.UtcNow), ct) > 0) return SeatResult.Held;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Updating this one row makes every server queue here, so the count below cannot be raced.
        await db.Organisations.Where(o => o.Id == organisationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.SeatLock, o => o.SeatLock + 1), ct);
        if (!await Live().AnyAsync(s => s.UserId == userId, ct))
        {
            await db.Seats.Where(s => s.LastHeartbeatAt <= DateTimeOffset.UtcNow.AddMinutes(-limits.HeartbeatMinutes) ||
                s.LastActivityAt <= DateTimeOffset.UtcNow.AddMinutes(-limits.IdleMinutes)).ExecuteDeleteAsync(ct);
            if (maximum is { } max && await db.Seats.CountAsync(s => s.OrganisationId == organisationId, ct) >= max) return SeatResult.Full;
            var now = await db.Organisations.Where(o => o.Id == organisationId).Select(_ => DateTimeOffset.UtcNow).SingleAsync(ct);
            var seat = new Seat { UserId = userId, OrganisationId = organisationId, TakenAt = now, LastHeartbeatAt = now, LastActivityAt = now };
            db.Seats.Add(seat);
            await db.SaveChangesAsync(ct);
            db.Entry(seat).State = EntityState.Detached;
        }
        await transaction.CommitAsync(ct);
        return SeatResult.Held;
    }

    /// <summary>An open but idle app. Keeps a live seat connected without counting as activity.</summary>
    public async Task<bool> HeartbeatAsync(Guid userId, CancellationToken ct) =>
        await Live().Where(s => s.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastHeartbeatAt, _ => DateTimeOffset.UtcNow), ct) > 0;

    public Task<int> ReleaseAsync(Guid userId, CancellationToken ct) => db.Seats.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);

    public Task<List<Seat>> ListAsync(CancellationToken ct) => Live().AsNoTracking().OrderBy(s => s.TakenAt).ThenBy(s => s.UserId).ToListAsync(ct);

    public Task TouchSessionAsync(Guid sessionId, CancellationToken ct) => db.UserSessions
        .Where(s => s.Id == sessionId && s.LastSeenAt <= DateTimeOffset.UtcNow.AddSeconds(-WriteIntervalSeconds))
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, _ => DateTimeOffset.UtcNow), ct);

    /// <summary>Frees the seat at sign-out unless the person is still connected on another device.</summary>
    public async Task ReleaseIfLastDeviceAsync(Guid userId, CancellationToken ct)
    {
        if (!await db.UserSessions.AnyAsync(s => s.UserId == userId && s.LastSeenAt > DateTimeOffset.UtcNow.AddMinutes(-limits.HeartbeatMinutes), ct))
            await ReleaseAsync(userId, ct);
    }
}
