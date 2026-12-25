using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Access;

public static class FirstAdministrator
{
    /// <summary>
    /// There are no default credentials. This works only while no System Administrator exists, so it cannot be
    /// used later to slip in an extra administrator without an audited sign-in.
    /// </summary>
    public static async Task CreateAsync(CustodiaDbContext db, string userName, string? password, CancellationToken ct)
    {
        var role = await db.Roles.SingleOrDefaultAsync(r => r.IsBuiltIn && r.Name == DefaultRoles.SystemAdministrator, ct)
            ?? throw new DomainException("Run the migrator before creating an administrator.");
        if (await db.Users.AnyAsync(u => u.RoleId == role.Id, ct))
            throw new DomainException("A System Administrator already exists. Use the app to add more users.");
        db.Add(new User(role.OrganisationId, userName, userName, PasswordHasher.Hash(password)) { RoleId = role.Id });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The way back in when no administrator can sign in. It needs access to the server, never gives anyone more rights, signs that
    /// person out everywhere, and is in the audit history.
    /// </summary>
    public static async Task ResetPasswordAsync(CustodiaDbContext db, string userName, string? password, CancellationToken ct)
    {
        var name = Guard.Normalise(userName);
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalisedUserName == name && u.ExternalId == null
            && db.Roles.Any(r => r.Id == u.RoleId && r.IsBuiltIn && r.Name == DefaultRoles.SystemAdministrator), ct)
            ?? throw new DomainException($"'{userName}' is not a System Administrator with a Custodia password.");
        if (!user.IsActive) throw new DomainException($"'{userName}' is turned off. Another administrator must turn the account on first.");
        user.SetPasswordHash(PasswordHasher.Hash(password));
        user.RecordSuccessfulSignIn(); // clears any lock
        db.RemoveRange(await db.UserSessions.Where(s => s.UserId == user.Id).ToListAsync(ct));
        db.Audit(user.OrganisationId, "password_reset_on_server", nameof(User), user.Id);
        await db.SaveChangesAsync(ct);
    }
}
