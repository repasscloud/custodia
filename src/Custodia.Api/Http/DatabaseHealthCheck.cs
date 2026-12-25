using Custodia.Domain.Common;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Custodia.Api.Http;

/// <summary>Not ready until the database is reachable and migrated for this build.</summary>
public sealed class DatabaseHealthCheck(IServiceScopeFactory scopes, IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CustodiaDbContext>();
            await DatabaseEngine.CheckAsync(db, configuration["Database:Provider"], ct);
            return (await db.Database.GetPendingMigrationsAsync(ct)).Any()
                ? HealthCheckResult.Unhealthy("Database migrations are pending. Run Custodia.Migrator.")
                : HealthCheckResult.Healthy();
        }
        catch (DomainException error)
        {
            return HealthCheckResult.Unhealthy(error.Message, error);
        }
        catch (Exception error)
        {
            return HealthCheckResult.Unhealthy("The database is not reachable.", error);
        }
    }
}
