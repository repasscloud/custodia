using Custodia.Api.Http;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Assets;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Access;

/// <summary>Nobody can give, or take over, more than they have. Without this, anyone who manages users could make themselves an administrator.</summary>
public static class Grants
{
    public static void RequireHeld(this CurrentUserContext current, IEnumerable<string> permissions)
    {
        if (!permissions.All(current.Can))
            throw new ApiException(403, "exceeds_own_rights", "This role can do more than yours, so you cannot give it, change it or manage its users.");
    }

    public static void RequireWholeOrganisation(this CurrentUserContext current)
    {
        if (current.Required.DepartmentScopeId is not null)
            throw new ApiException(403, "forbidden", "Your account is limited to one department, and this affects the whole organisation.");
    }

    /// <summary>Checks a role together with the department it is limited to.</summary>
    public static async Task RequireMayGrantAsync(this CurrentUserContext current, CustodiaDbContext db, Guid roleId, Guid? departmentId, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roleId, ct) ?? throw new DomainException("The role does not exist.", "RoleId");
        current.RequireHeld(role.Permissions);
        if (current.Required.DepartmentScopeId is not { } mine) return;
        if (departmentId is not { } wanted || !(await db.SelfAndDescendantsAsync<Department>(mine, ct)).Contains(wanted))
            throw new ApiException(403, "exceeds_own_rights", "You can only manage users who are limited to your own department.");
    }

    /// <summary>
    /// Someone must hold every right, or the missing ones could never be given again. They need a password, so that a problem at the
    /// sign-in provider can never lock everyone out. Call it after saving, in a serializable transaction.
    /// </summary>
    public static async Task RequireAdministratorAsync(this CustodiaDbContext db, CancellationToken ct)
    {
        var full = (await db.Roles.AsNoTracking().ToListAsync(ct)).Where(r => Permissions.All.IsSubsetOf(r.Permissions)).Select(r => r.Id).ToList();
        if (!await db.Users.AnyAsync(u => u.IsActive && u.ExternalId == null && u.DepartmentScopeId == null && full.Contains(u.RoleId), ct))
            throw new DomainException("At least one active user with a password must be a System Administrator, for the whole organisation.");
    }
}
