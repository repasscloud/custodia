using System.Data;
using Custodia.Api.Http;
using Custodia.Api.Licensing;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Settings;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Access;

public static class RoleEndpoints
{
    public static void MapRoles(this IEndpointRouteBuilder app)
    {
        var roles = app.MapGroup("/api/roles").WithTags("Users").Requires(Permissions.UsersManage).WithoutSeat();
        roles.MapGet("/", async (CustodiaDbContext db, CancellationToken ct) =>
            (await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct)).Select(Describe));
        roles.MapPost("/", Create);
        roles.MapPut("/{id:guid}", Update);
        roles.MapDelete("/{id:guid}", Delete);
    }

    private static RoleDto Describe(Role r) => new(r.Id, r.Version, r.Name, r.IsBuiltIn, r.Permissions);

    private static async Task<IResult> Create(RoleInput input, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct)
    {
        current.RequireWholeOrganisation();
        var role = new Role(current.OrganisationId, input.Name, input.Permissions ?? []);
        current.RequireHeld(role.Permissions);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await RequireFreeNameAsync(db, role, ct);
        db.Add(role);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Created($"/api/roles/{role.Id}", Describe(role));
    }

    private static async Task<RoleDto> Update(Guid id, RoleInput input, HttpRequest http, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct)
    {
        current.RequireWholeOrganisation();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var role = await FindAsync(db, id, http, ct);
        // Both what it had and what it gets: taking rights from a stronger role is not allowed either.
        current.RequireHeld(role.Permissions);
        role.Change(input.Name, input.Permissions ?? []);
        current.RequireHeld(role.Permissions);
        await RequireFreeNameAsync(db, role, ct);
        await db.SaveChangesAsync(ct);
        await db.RequireAdministratorAsync(ct);
        await transaction.CommitAsync(ct);
        return Describe(role);
    }

    private static async Task<IResult> Delete(Guid id, HttpRequest http, CustodiaDbContext db, SettingsStore settings, CurrentUserContext current, CancellationToken ct)
    {
        current.RequireWholeOrganisation();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var role = await FindAsync(db, id, http, ct);
        current.RequireHeld(role.Permissions);
        role.RequireCustom();
        if (await db.Users.CountAsync(u => u.RoleId == id, ct) is > 0 and var users)
            throw new ApiException(409, "in_use", $"{users} {(users == 1 ? "user has" : "users have")} this role. Give them another role first.");
        // These are saved as text, so the database cannot protect them.
        if ((await settings.SavedSsoAsync(ct)).Value?.Groups.Any(g => g.RoleId == id) == true)
            throw new ApiException(409, "in_use", "A single sign-on group gives this role. Change the group in Server settings first.");
        db.Remove(role);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<Role> FindAsync(CustodiaDbContext db, Guid id, HttpRequest http, CancellationToken ct)
    {
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Role");
        http.RequireMatch(role);
        return role;
    }

    // PostgreSQL would accept "Auditor" beside "auditor".
    private static async Task RequireFreeNameAsync(CustodiaDbContext db, Role role, CancellationToken ct)
    {
        var names = await db.Roles.Where(r => r.Id != role.Id).Select(r => r.Name).ToListAsync(ct);
        if (names.Exists(n => Guard.Normalise(n) == Guard.Normalise(role.Name))) throw new ApiException(409, "duplicate", "Another role already has this name.");
    }
}
