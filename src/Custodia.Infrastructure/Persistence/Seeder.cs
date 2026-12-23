using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Organisation;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Persistence;

public static class Seeder
{
    /// <summary>Creates the organisation with its default statuses and roles. Does nothing on later runs.</summary>
    public static async Task<Guid> SeedAsync(CustodiaDbContext db, string organisationName, CancellationToken ct)
    {
        if (await db.Organisations.FirstOrDefaultAsync(ct) is { } existing) return existing.Id;

        var organisation = new Organisation(organisationName);
        db.Add(organisation);
        db.AddRange(DefaultStatuses.All.Select((s, i) => new AssetStatus(organisation.Id, s.Name, s.Kind, i)));
        db.AddRange(DefaultRoles.All.Select(r => new Role(organisation.Id, r.Name, r.Permissions, isBuiltIn: true)));
        await db.SaveChangesAsync(ct);
        return organisation.Id;
    }
}
