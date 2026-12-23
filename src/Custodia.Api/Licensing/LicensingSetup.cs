using Custodia.Api.Access;
using Custodia.Api.Http;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Infrastructure.Licensing;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Custodia.Api.Licensing;

/// <summary>Marks endpoints usable without a seat: signing in, user administration and the licence itself.</summary>
public sealed class NoSeatRequired;

public static class LicensingSetup
{
    public static IServiceCollection AddCustodiaLicensing(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new LicenceVerifier(TrustedKeys.All));
        services.AddSingleton(s => new LicenceProvider(s.GetRequiredService<LicenceVerifier>(), configuration["Licence:FilePath"],
            s.GetRequiredService<TimeProvider>()));
        services.AddSingleton(SeatLimits.From(configuration.GetValue("Seats:HeartbeatTimeoutMinutes", 5), configuration.GetValue("Seats:IdleTimeoutMinutes", 30)));
        return services.AddScoped<SeatService>();
    }

    public static TBuilder WithoutSeat<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new NoSeatRequired());

    /// <summary>Runs after authorisation. Endpoints need a seat unless marked, so new ones are covered by default.</summary>
    public static IApplicationBuilder UseSeats(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var current = context.RequestServices.GetRequiredService<CurrentUserContext>();
        if (current.User is { } user && context.GetEndpoint() is { } endpoint && endpoint.Metadata.GetMetadata<NoSeatRequired>() is null)
            await TakeSeat(context.RequestServices, user, current.Session!, context.RequestAborted);
        await next(context);
    });

    private static async Task TakeSeat(IServiceProvider services, User user, UserSession session, CancellationToken ct)
    {
        var licence = services.GetRequiredService<LicenceProvider>().Current;
        if (licence.Claims is not { } claims)
            throw new ApiException(402, "licence_required", $"{licence.Problem} A System Administrator needs to install a valid licence.");
        var seats = services.GetRequiredService<SeatService>();
        if (await seats.UseAsync(user.OrganisationId, user.Id, claims.MaxConcurrentUsers, ct) == SeatResult.Full)
            throw new ApiException(409, "seats_full",
                $"All {claims.MaxConcurrentUsers} seats are in use. Try again when someone finishes, or ask an administrator.");
        await seats.TouchSessionAsync(session.Id, ct);
    }

    public static void MapLicensing(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/session/heartbeat", async (HeartbeatRequest request, HttpContext context, CurrentUserContext current,
            SeatService seats, CancellationToken ct) =>
        {
            var held = true;
            if (request.Active)
            {
                // A full server is an answer here, not an error: the app shows it and keeps the user's work.
                try { await TakeSeat(context.RequestServices, current.Required, current.Session!, ct); }
                catch (ApiException e) when (e.Code is "seats_full" or "licence_required") { held = false; }
            }
            else
            {
                held = await seats.HeartbeatAsync(current.Required.Id, ct);
                await seats.TouchSessionAsync(current.Session!.Id, ct);
            }
            return new HeartbeatResponse(held, 60);
        }).WithTags("Sign-in").WithoutSeat();

        app.MapGet("/api/licence", async (LicenceProvider licence, SeatService seats, CancellationToken ct) =>
        {
            var (claims, problem) = licence.Current;
            return new LicenceDto(claims is not null, problem, claims?.Organisation, claims?.Edition, claims?.MaxConcurrentUsers,
                claims?.ExpiresAt, TrustedKeys.IsDemoBuild, (await seats.ListAsync(ct)).Count);
        }).WithTags("Licence").Requires(Permissions.SystemManage).WithoutSeat();

        app.MapGet("/api/seats", async (SeatService seats, CustodiaDbContext db, CancellationToken ct) =>
        {
            var held = await seats.ListAsync(ct);
            var ids = held.Select(s => s.UserId).ToList();
            var names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
            return held.Select(s => new SeatDto(s.UserId, names[s.UserId], s.TakenAt, s.LastActivityAt));
        }).WithTags("Licence").Requires(Permissions.SystemManage).WithoutSeat();

        app.MapDelete("/api/seats/{userId:guid}", async (Guid userId, SeatService seats, CustodiaDbContext db, CurrentUserContext current, CancellationToken ct) =>
        {
            if (await seats.ReleaseAsync(userId, ct) == 0) throw ApiException.NotFound("Seat");
            db.Audit(current.OrganisationId, "seat_released", nameof(User), userId);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).WithTags("Licence").Requires(Permissions.SystemManage).WithoutSeat();
    }
}
