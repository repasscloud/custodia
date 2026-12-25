using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Labels;
using Custodia.Domain.Organisation;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Infrastructure.Persistence;

public static class Seeder
{
    /// <summary>Creates the organisation with its default statuses and roles. Later runs only give System Administrators any new permissions.</summary>
    public static async Task<Guid> SeedAsync(CustodiaDbContext db, string organisationName, CancellationToken ct)
    {
        if (await db.Organisations.FirstOrDefaultAsync(ct) is { } existing)
        {
            // A new release may add permissions. Someone must hold them, because nobody can give more than they have.
            var admin = await db.Roles.SingleOrDefaultAsync(r => r.OrganisationId == existing.Id && r.IsBuiltIn && r.Name == DefaultRoles.SystemAdministrator, ct);
            if (admin is not null && !Permissions.All.SetEquals(admin.Permissions))
            {
                admin.SetPermissions(Permissions.All);
                await db.SaveChangesAsync(ct);
            }
            return existing.Id;
        }

        var organisation = new Organisation(organisationName);
        db.Add(organisation);
        db.AddRange(DefaultStatuses.All.Select((s, i) => new AssetStatus(organisation.Id, s.Name, s.Kind, i)));
        db.AddRange(DefaultRoles.All.Select(r => new Role(organisation.Id, r.Name, r.Permissions, isBuiltIn: true)));
        LabelTemplate Label(string name, LabelCode code, params LabelLine[] lines)
        {
            var template = new LabelTemplate(organisation.Id, name);
            template.Update(name, code, null, lines);
            db.Add(template);
            return template;
        }
        Label("Roll, QR, 50 x 25 mm", LabelCode.Qr, LabelLine.Name, LabelLine.SerialNumber).Layout(LabelPaper.Roll, 50, 25, 1, 1, 0, 0, 0, 0);
        Label("Roll, barcode, 62 x 29 mm", LabelCode.Code128, LabelLine.Name).Layout(LabelPaper.Roll, 62, 29, 1, 1, 0, 0, 0, 0);
        Label("A4 sheet, QR, 24 labels", LabelCode.Qr, LabelLine.Name, LabelLine.SerialNumber).Layout(LabelPaper.A4, 70, 37, 3, 8, 0, 0.5m, 0, 0);
        await db.SaveChangesAsync(ct);
        return organisation.Id;
    }
}
