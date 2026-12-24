using System.Security.Claims;
using System.Text.Encodings.Web;
using Custodia.Api.Http;
using Custodia.Domain.Access;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Custodia.Api.Access;

/// <summary>The signed-in user for this request, read fresh so revoked access stops working at once.</summary>
public sealed class CurrentUserContext : IActor
{
    public User? User { get; set; }
    public Role? Role { get; set; }
    public UserSession? Session { get; set; }

    public Guid? Id => User?.Id;
    public string Name => User?.DisplayName ?? ActsAs ?? "Anonymous";
    /// <summary>For work the server does by itself.</summary>
    public string? ActsAs { get; set; }
    public string Source { get; set; } = "api";
    public User Required => User ?? throw new ApiException(401, "unauthorised", "Sign in to continue.");
    public Guid OrganisationId => Required.OrganisationId;
    public bool Can(string permission) => Role?.Permissions.Contains(permission) == true;
}

public sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    CurrentUserContext current, TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Session";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();

        // Resolved here, not injected, so health checks and anonymous calls work without a database.
        var db = Context.RequestServices.GetRequiredService<CustodiaDbContext>();
        var hash = SessionToken.Hash(header["Bearer ".Length..].Trim());
        var now = clock.GetUtcNow();
        var found = await (
            from session in db.UserSessions
            join user in db.Users on session.UserId equals user.Id
            join role in db.Roles on user.RoleId equals role.Id
            where session.TokenHash == hash && session.ExpiresAt > now && user.IsActive
            select new { session, user, role }).AsNoTracking().FirstOrDefaultAsync(Context.RequestAborted);
        if (found is null) return AuthenticateResult.Fail("Unknown or expired session.");

        (current.User, current.Role, current.Session) = (found.user, found.role, found.session);
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, found.user.Id.ToString()),
             .. found.role.Permissions.Select(p => new Claim("permission", p))], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        Write(401, "unauthorised", "Sign in to continue.");

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        Write(403, "forbidden", "You do not have permission to do this.");

    private Task Write(int status, string code, string message)
    {
        Response.StatusCode = status;
        return Response.WriteAsJsonAsync(ApiExceptionHandler.Problem(status, code, message), options: null,
            contentType: "application/problem+json");
    }
}

public static class AccessSetup
{
    public static IServiceCollection AddCustodiaAccess(this IServiceCollection services)
    {
        services.AddScoped<CurrentUserContext>().AddScoped<SessionIssuer>().AddSingleton<OpenIdProvider>();
        services.AddScoped<IActor>(s => s.GetRequiredService<CurrentUserContext>());
        services.AddAuthentication(SessionAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null);
        // Endpoints are private unless they opt out, so a forgotten attribute fails safe.
        services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services;
    }

    public static TBuilder Requires<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(p => p.RequireAuthenticatedUser().RequireClaim("permission", permission));
}
