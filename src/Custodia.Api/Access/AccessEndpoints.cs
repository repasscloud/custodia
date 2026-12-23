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
        auth.MapGet("/me", (CurrentUserContext current) => Describe(current.Required, current.Role!));
        auth.MapPost("/change-password", ChangePassword);

        var users = app.MapGroup("/api/users").WithTags("Users").Requires(Permissions.UsersManage).WithoutSeat();
        users.MapGet("/", ListUsers);
        users.MapPost("/", CreateUser);
        users.MapPut("/{id:guid}", UpdateUser);
        users.MapPost("/{id:guid}/reset-password", ResetPassword);
        app.MapGet("/api/roles", async (CustodiaDbContext db, CancellationToken ct) =>
            (await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct))
                .Select(r => new RoleDto(r.Id, r.Version, r.Name, r.IsBuiltIn, r.Permissions)))
            .WithTags("Users").Requires(Permissions.UsersManage).WithoutSeat();
    }

    private static CurrentUser Describe(User user, Role role) =>
        new(user.Id, user.UserName, user.DisplayName, role.Name, role.Permissions, user.DepartmentScopeId);

    private static async Task<SignInResponse> SignIn(SignInRequest request, CustodiaDbContext db, CurrentUserContext current,
        IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        // One message for every failure, so an attacker cannot learn which names exist or are locked.
        var failure = new ApiException(401, "sign_in_failed",
            "The user name or password is incorrect, or the account is temporarily locked.");
        var now = clock.GetUtcNow();
        var name = Guard.Normalise(request.UserName ?? "");
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalisedUserName == name, ct);
        var correct = PasswordHasher.Verify(request.Password ?? "", user?.PasswordHash ?? PasswordHasher.Decoy);
        if (user is null || !user.IsActive || user.IsLocked(now)) throw failure;

        current.User = user;
        if (!correct)
        {
            user.RecordFailedSignIn(now, MaxAttempts, LockFor);
            db.Audit(user.OrganisationId, "sign_in_failed", nameof(User), user.Id);
            await db.SaveChangesAsync(ct);
            throw failure;
        }

        var limit = configuration.GetValue("Sessions:MaxDevicesPerUser", 5);
        await db.UserSessions.Where(s => s.UserId == user.Id && s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        var sessions = await db.UserSessions.Where(s => s.UserId == user.Id).OrderBy(s => s.LastSeenAt).ToListAsync(ct);
        // The least recently used device is signed out, so a lost phone can never lock someone out.
        db.RemoveRange(sessions.Take(Math.Max(0, sessions.Count - limit + 1)));

        var token = SessionToken.Create();
        var session = new UserSession(user.Id, SessionToken.Hash(token), request.DeviceName, now,
            now.AddDays(configuration.GetValue("Sessions:LifetimeDays", 30)));
        db.Add(session);
        user.RecordSuccessfulSignIn();
        db.Audit(user.OrganisationId, "signed_in", nameof(User), user.Id, new { session.DeviceName });
        await db.SaveChangesAsync(ct);
        var role = await db.Roles.AsNoTracking().SingleAsync(r => r.Id == user.RoleId, ct);
        return new SignInResponse(token, session.ExpiresAt, Describe(user, role));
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
        if (!PasswordHasher.Verify(request.CurrentPassword ?? "", user.PasswordHash))
            throw new DomainException("Current password is incorrect.", "CurrentPassword");
        user.SetPasswordHash(PasswordHasher.Hash(request.NewPassword));
        await db.SaveChangesAsync(ct);
        // Other devices may belong to whoever knew the old password.
        await db.UserSessions.Where(s => s.UserId == user.Id && s.Id != current.Session!.Id).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    private static async Task<List<UserDto>> ListUsers(CustodiaDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await (from u in db.Users join r in db.Roles on u.RoleId equals r.Id
                      orderby u.DisplayName
                      select new UserDto(u.Id, u.Version, u.UserName, u.DisplayName, r.Id, r.Name, u.DepartmentScopeId,
                          u.IsActive, u.LockedUntil > now)).ToListAsync(ct);
    }

    private static async Task<IResult> CreateUser(CreateUserRequest request, CustodiaDbContext db, CurrentUserContext current,
        CancellationToken ct)
    {
        var user = new User(current.OrganisationId, request.UserName, request.DisplayName, PasswordHasher.Hash(request.Password))
        {
            RoleId = request.RoleId, DepartmentScopeId = request.DepartmentScopeId,
        };
        db.Add(user);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/users/{user.Id}", new { user.Id, user.Version });
    }

    private static async Task<IResult> UpdateUser(Guid id, UpdateUserRequest request, HttpRequest http, CustodiaDbContext db,
        CancellationToken ct)
    {
        // Serialised so two administrators cannot each demote the other and leave nobody in charge.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw ApiException.NotFound("User");
        http.RequireMatch(user);
        user.Rename(request.DisplayName);
        (user.RoleId, user.DepartmentScopeId, user.IsActive) = (request.RoleId, request.DepartmentScopeId, request.IsActive);
        await db.SaveChangesAsync(ct);

        var roles = await db.Roles.AsNoTracking().ToListAsync(ct);
        var admins = roles.Where(r => r.Permissions.Contains(Permissions.UsersManage)).Select(r => r.Id).ToList();
        if (!await db.Users.AnyAsync(u => u.IsActive && admins.Contains(u.RoleId), ct))
            throw new DomainException("At least one active user must be able to manage users.");
        if (!user.IsActive)
        {
            await db.UserSessions.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
            await db.Seats.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return Results.Ok(new { user.Id, user.Version });
    }

    private static async Task<IResult> ResetPassword(Guid id, ResetPasswordRequest request, CustodiaDbContext db, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw ApiException.NotFound("User");
        user.SetPasswordHash(PasswordHasher.Hash(request.NewPassword));
        user.RecordSuccessfulSignIn(); // clears any lock
        await db.SaveChangesAsync(ct);
        await db.UserSessions.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }
}
