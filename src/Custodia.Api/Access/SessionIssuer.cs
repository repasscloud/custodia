using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Access;

/// <summary>Every way of signing in ends here, so device limits, seats and history work the same for all of them.</summary>
public sealed class SessionIssuer(CustodiaDbContext db, IConfiguration configuration, TimeProvider clock)
{
    public async Task<SignInResponse> IssueAsync(User user, string deviceName, TimeSpan? lifetime, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var limit = configuration.GetValue("Sessions:MaxDevicesPerUser", 5);
        await db.UserSessions.Where(s => s.UserId == user.Id && s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        var sessions = await db.UserSessions.Where(s => s.UserId == user.Id).OrderBy(s => s.LastSeenAt).ThenBy(s => s.Id).ToListAsync(ct);
        // The least recently used device is signed out, so a lost phone can never lock someone out.
        db.RemoveRange(sessions.Take(Math.Max(0, sessions.Count - limit + 1)));

        var token = SessionToken.Create();
        var session = new UserSession(user.Id, SessionToken.Hash(token), deviceName, now,
            now + (lifetime ?? TimeSpan.FromDays(configuration.GetValue("Sessions:LifetimeDays", 30))));
        db.Add(session);
        user.RecordSuccessfulSignIn();
        db.Audit(user.OrganisationId, "signed_in", nameof(User), user.Id, new { session.DeviceName });
        await db.SaveChangesAsync(ct);
        var role = await db.Roles.AsNoTracking().SingleAsync(r => r.Id == user.RoleId, ct);
        return new SignInResponse(token, session.ExpiresAt, Describe(user, role));
    }

    public static CurrentUser Describe(User user, Role role) =>
        new(user.Id, user.UserName, user.DisplayName, role.Name, role.Permissions, user.DepartmentScopeId, user.IsExternal);
}
