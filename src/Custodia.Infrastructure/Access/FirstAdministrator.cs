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
}
