using System.Net;
using Custodia.Api.Http;
using Custodia.Api.Licensing;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Settings;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Access;

/// <summary>
/// The app opens /sign-in/start in the system browser. The provider sends the browser back to /sign-in/callback, which returns it to the
/// app with a one-time code. The app then swaps the code, plus a secret it never sent through the browser, for a normal session.
/// </summary>
public static class SingleSignOnEndpoints
{
    public const string AppScheme = "com.repasscloud.custodia";
    private static readonly TimeSpan TimeToSignIn = TimeSpan.FromMinutes(10), TimeToFinish = TimeSpan.FromMinutes(2);

    public static void MapSingleSignOn(this IEndpointRouteBuilder app)
    {
        // Outside /api, because a browser cannot send the version header when it follows a link.
        app.MapGet("/sign-in/start", Start).AllowAnonymous().WithoutSeat().ExcludeFromDescription().RequireRateLimiting("sign-in");
        app.MapGet("/sign-in/callback", Callback).AllowAnonymous().WithoutSeat().ExcludeFromDescription();
        var auth = app.MapGroup("/api/auth").WithTags("Sign-in").WithoutSeat();
        auth.MapGet("/options", async (SettingsStore store, CancellationToken ct) =>
            new SignInOptions((await store.SsoAsync(ct)) is { Enabled: true } sso ? sso.Name : null)).AllowAnonymous();
        auth.MapPost("/sso/finish", Finish).AllowAnonymous();
    }

    private static async Task<IResult> Start(string? challenge, string? @return, HttpContext http, SettingsStore store, OpenIdProvider provider, CustodiaDbContext db,
        TimeProvider clock, ILogger<OpenIdProvider> log, CancellationToken ct)
    {
        if (challenge is not { Length: 64 } || !challenge.All(char.IsAsciiHexDigit) || Destination(@return, "") is null)
            return Message(http, 400, "This link is not complete. Go back to Custodia and start again.");
        if (await store.SsoAsync(ct) is not { Enabled: true } settings) return Message(http, 404, "Single sign-on is not turned on for this server.");
        var (state, nonce, verifier) = (SessionToken.Create(), SessionToken.Create(), SessionToken.Create());
        string address;
        try { address = await provider.StartUrlAsync(settings, state, nonce, verifier, ct); }
        catch (IntegrationException e)
        {
            log.LogError(e, "Single sign-on could not start");
            return Message(http, 502, e.Message);
        }
        var now = clock.GetUtcNow();
        await db.SignInAttempts.Where(a => a.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        db.Add(new SignInAttempt(SessionToken.Hash(state), nonce, verifier, challenge.ToUpperInvariant(), @return!, now + TimeToSignIn));
        await db.SaveChangesAsync(ct);
        Protect(http);
        return Results.Redirect(address);
    }

    private static async Task<IResult> Callback(string? code, string? state, string? error, HttpContext http, SettingsStore store, OpenIdProvider provider,
        CustodiaDbContext db, CurrentUserContext current, TimeProvider clock, ILogger<OpenIdProvider> log, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = SessionToken.Hash(state ?? "");
        var attempt = await db.SignInAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.StateHash == hash && a.ExpiresAt > now, ct);
        // Claimed in one step, so an answer cannot be used twice even at the same moment.
        if (attempt is null || await db.SignInAttempts.Where(a => a.Id == attempt.Id && !a.IsClaimed).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsClaimed, true), ct) == 0)
            return Message(http, 400, "This sign-in has expired or was already used. Go back to Custodia and start again.");

        Guid? userId = null;
        string? problem = null;
        try
        {
            if (error is not null || code is null) throw new IntegrationException(error == "access_denied" ? "Sign-in was cancelled or refused." : "The sign-in provider did not complete the sign-in. Try again.");
            if (await store.SsoAsync(ct) is not { Enabled: true } settings) throw new IntegrationException("Single sign-on is not turned on for this server.");
            userId = await AdmitAsync(settings, await provider.FinishAsync(settings, code, attempt.Nonce, attempt.CodeVerifier, ct), db, current, ct);
        }
        catch (IntegrationException e)
        {
            log.LogWarning(e, "A single sign-on attempt failed. Provider's error: {Error}", error is null ? "none" : new string([.. error.Where(char.IsAsciiLetterOrDigit).Take(60)]));
            problem = e.Message;
        }
        catch (DbUpdateException e)
        {
            log.LogWarning(e, "A single sign-on account could not be saved");
            problem = "Your account could not be updated. Try again.";
        }
        var once = SessionToken.Create();
        var (onceHash, until) = (SessionToken.Hash(once), clock.GetUtcNow() + TimeToFinish);
        await db.SignInAttempts.Where(a => a.Id == attempt.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.CodeHash, onceHash)
            .SetProperty(a => a.UserId, userId).SetProperty(a => a.Error, problem).SetProperty(a => a.ExpiresAt, until), ct);
        Protect(http);
        return Results.Redirect(Destination(attempt.ReturnTo, once)!);
    }

    /// <summary>Creates or updates the account from the provider's groups. Nobody outside a listed group gets in.</summary>
    private static async Task<Guid> AdmitAsync(SsoSettings settings, SsoIdentity identity, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.ExternalIssuer == identity.Issuer && u.ExternalId == identity.Id, ct);
        current.User = user;
        var group = settings.Groups.FirstOrDefault(g => identity.Groups.Contains(g.Group));
        // A deleted department must refuse, never turn into access to every department.
        var usable = group is not null && await db.Roles.AnyAsync(r => r.Id == group.RoleId, ct)
            && (group.DepartmentId is null || await db.Departments.AnyAsync(d => d.Id == group.DepartmentId, ct));
        if (!usable || user is { IsActive: false })
        {
            var organisation = user?.OrganisationId ?? await db.Organisations.Select(o => o.Id).SingleAsync(ct);
            db.Audit(organisation, "sso_refused", nameof(User), user?.Id ?? Guid.Empty, new { identity.UserName, Groups = identity.Groups.Take(50) });
            await db.SaveChangesAsync(ct);
            if (user is not null)
            {
                await db.UserSessions.Where(s => s.UserId == user.Id).ExecuteDeleteAsync(ct);
                await db.Seats.Where(s => s.UserId == user.Id).ExecuteDeleteAsync(ct);
            }
            throw new IntegrationException(user is { IsActive: false } ? "Your Custodia account is turned off. Ask your administrator."
                : "You are not in a group that may use Custodia. Ask your administrator.");
        }
        if (user is null)
        {
            user = User.FromProvider(await db.Organisations.Select(o => o.Id).SingleAsync(ct), await FreeNameAsync(identity.UserName, db, ct), Short(identity.DisplayName, 200), identity.Issuer, identity.Id);
            db.Add(user);
            current.User = user;
        }
        user.Rename(Short(identity.DisplayName, 200));
        (user.RoleId, user.DepartmentScopeId) = (group!.RoleId, group.DepartmentId);
        await db.SaveChangesAsync(ct);
        return user.Id;
    }

    /// <summary>A local account with the same name stays separate: a matching name does not prove it is the same person.</summary>
    private static async Task<string> FreeNameAsync(string wanted, CustodiaDbContext db, CancellationToken ct)
    {
        foreach (var name in new[] { Short(wanted, 100), $"{Short(wanted, 80)} (single sign-on)" })
        {
            var normalised = Guard.Normalise(name);
            if (!await db.Users.AnyAsync(u => u.NormalisedUserName == normalised, ct)) return name;
        }
        return $"{Short(wanted, 60)} {Guid.NewGuid():N}";
    }

    private static async Task<SignInResponse> Finish(FinishSsoRequest request, CustodiaDbContext db, SettingsStore store, SessionIssuer sessions, CurrentUserContext current,
        TimeProvider clock, CancellationToken ct)
    {
        var (code, challenge, now) = (SessionToken.Hash(request.Code ?? ""), SessionToken.Hash(request.Verifier ?? ""), clock.GetUtcNow());
        var attempt = await db.SignInAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.CodeHash == code && a.Challenge == challenge && a.ExpiresAt > now, ct);
        if (attempt is null || await db.SignInAttempts.Where(a => a.Id == attempt.Id).ExecuteDeleteAsync(ct) == 0)
            throw new ApiException(401, "sign_in_failed", "This sign-in has expired or was already used. Start again.");
        if (attempt.Error is not null) throw new ApiException(401, "sign_in_failed", attempt.Error);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == attempt.UserId && u.IsActive, ct);
        if (user is null || await store.SsoAsync(ct) is not { Enabled: true } settings) throw new ApiException(401, "sign_in_failed", "Your Custodia account is turned off. Ask your administrator.");
        current.User = user;
        return await sessions.IssueAsync(user, request.DeviceName, TimeSpan.FromHours(settings.SessionHours), ct);
    }

    /// <summary>Only these three places, so a sign-in can never be sent to someone else's site.</summary>
    private static string? Destination(string? returnTo, string code) => returnTo switch
    {
        "web" => $"/#sign-in={code}", // after the #, so it stays out of logs
        "app" => $"{AppScheme}://sign-in?code={code}",
        _ when ushort.TryParse(returnTo, out var port) && port >= 1024 => $"http://127.0.0.1:{port}/sign-in?code={code}",
        _ => null,
    };

    private static string Short(string text, int most) => text.Length <= most ? text : text[..most];

    private static void Protect(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private static IResult Message(HttpContext http, int status, string text)
    {
        Protect(http);
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
        return Results.Content($"<!doctype html><html lang=\"en\"><meta name=\"viewport\" content=\"width=device-width\"><title>Custodia</title><p>{WebUtility.HtmlEncode(text)}</p>",
            "text/html; charset=utf-8", statusCode: status);
    }
}
