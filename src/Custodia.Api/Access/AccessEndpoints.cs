using Custodia.Api.Http;
using Custodia.Api.Licensing;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Licensing;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Access;

public static class AccessEndpoints
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);

    public static void MapAccess(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth").WithTags("Sign-in").WithoutSeat();
        auth.MapPost("/sign-in", SignIn).AllowAnonymous().RequireRateLimiting("sign-in");
        auth.MapPost("/sign-out", SignOut);
        auth.MapGet("/me", (CurrentUserContext current) => SessionIssuer.Describe(current.Required, current.Role!));
        auth.MapPost("/change-password", ChangePassword);

        var users = app.MapGroup("/api/users").WithTags("Users").Requires(Permissions.UsersManage).WithoutSeat();
        users.MapGet("/", ListUsers);
        users.MapPost("/", CreateUser);
        users.MapPut("/{id:guid}", UpdateUser);
        users.MapPost("/{id:guid}/reset-password", ResetPassword);
        app.MapRoles();
    }

    private static async Task<SignInResponse> SignIn(SignInRequest request, CustodiaDbContext db, CurrentUserContext current,
        SessionIssuer sessions, TimeProvider clock, CancellationToken ct)
    {
        // One message for every failure, so an attacker cannot learn which names exist or are locked.
        var failure = new ApiException(401, "sign_in_failed",
            "The user name or password is incorrect, or the account is temporarily locked.");
        var now = clock.GetUtcNow();
        var name = Guard.Normalise(request.UserName ?? "");
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalisedUserName == name, ct);
        var correct = PasswordHasher.Verify(request.Password ?? "", user?.PasswordHash ?? PasswordHasher.Decoy);
        if (user is null || !user.IsActive || user.IsExternal || user.IsLocked(now)) throw failure;

        current.User = user;
        if (!correct)
        {
            user.RecordFailedSignIn(now, MaxAttempts, LockFor);
            db.Audit(user.OrganisationId, "sign_in_failed", nameof(User), user.Id);
            await db.SaveChangesAsync(ct);
            throw failure;
        }

        return await sessions.IssueAsync(user, request.DeviceName, null, ct);
    }

    private static async Task<IResult> SignOut(CustodiaDbContext db, CurrentUserContext current, SeatService seats, CancellationToken ct)
    {
        await db.UserSessions.Where(s => s.Id == current.Session!.Id).ExecuteDeleteAsync(ct);
        await seats.ReleaseIfLastDeviceAsync(current.Required.Id, ct);
        db.Audit(current.OrganisationId, "signed_out", nameof(User), current.Required.Id);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangePassword(ChangePasswordRequest request, CustodiaDbContext db,
        CurrentUserContext current, CancellationToken ct)
    {
        var user = await db.Users.SingleAsync(u => u.Id == current.Required.Id, ct);
        if (user.IsExternal) throw NoPassword();
        if (!PasswordHasher.Verify(request.CurrentPassword ?? "", user.PasswordHash))
            throw new DomainException("Current password is incorrect.", "CurrentPassword");
        user.SetPasswordHash(PasswordHasher.Hash(request.NewPassword));
        await db.SaveChangesAsync(ct);
        // Other devices may belong to whoever knew the old password.
        await db.UserSessions.Where(s => s.UserId == user.Id && s.Id != current.Session!.Id).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    private static DomainException NoPassword() => new("This account uses single sign-on, so it has no Custodia password.");

    private static async Task<List<UserDto>> ListUsers(CustodiaDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await (from u in db.Users join r in db.Roles on u.RoleId equals r.Id
                      orderby u.DisplayName
                      select new UserDto(u.Id, u.Version, u.UserName, u.DisplayName, r.Id, r.Name, u.DepartmentScopeId,
                          u.IsActive, u.LockedUntil > now, u.ExternalId != null)).ToListAsync(ct);
    }

    private static async Task<IResult> CreateUser(CreateUserRequest request, CustodiaDbContext db, CurrentUserContext current,
        CancellationToken ct)
    {
        var user = new User(current.OrganisationId, request.UserName, request.DisplayName, PasswordHasher.Hash(request.Password))
        {
            RoleId = request.RoleId, DepartmentScopeId = request.DepartmentScopeId,
        };
        await current.RequireMayGrantAsync(db, user.RoleId, user.DepartmentScopeId, ct);
        db.Add(user);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/users/{user.Id}", new { user.Id, user.Version });
    }

    private static async Task<IResult> UpdateUser(Guid id, UpdateUserRequest request, HttpRequest http, CustodiaDbContext db,
        CurrentUserContext current, CancellationToken ct)
    {
        // Serialised so two administrators cannot each demote the other and leave nobody in charge.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw ApiException.NotFound("User");
        http.RequireMatch(user);
        if (user.IsExternal && (user.RoleId, user.DepartmentScopeId) != (request.RoleId, request.DepartmentScopeId))
            throw new DomainException("This account's role and department come from its single sign-on group. Change them in Server settings.", "RoleId");
        // Both what they had and what they get.
        await current.RequireMayGrantAsync(db, user.RoleId, user.DepartmentScopeId, ct);
        await current.RequireMayGrantAsync(db, request.RoleId, request.DepartmentScopeId, ct);
        user.Rename(request.DisplayName);
        (user.RoleId, user.DepartmentScopeId, user.IsActive) = (request.RoleId, request.DepartmentScopeId, request.IsActive);
        await db.SaveChangesAsync(ct);

        await db.RequireAdministratorAsync(ct);
        if (!user.IsActive)
        {
            await db.UserSessions.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
            await db.Seats.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return Results.Ok(new { user.Id, user.Version });
    }

    private static async Task<IResult> ResetPassword(Guid id, ResetPasswordRequest request, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw ApiException.NotFound("User");
        if (user.IsExternal) throw NoPassword();
        // Whoever sets the password can sign in as them.
        await current.RequireMayGrantAsync(db, user.RoleId, user.DepartmentScopeId, ct);
        user.SetPasswordHash(PasswordHasher.Hash(request.NewPassword));
        user.RecordSuccessfulSignIn(); // clears any lock
        await db.SaveChangesAsync(ct);
        await db.UserSessions.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }
}
