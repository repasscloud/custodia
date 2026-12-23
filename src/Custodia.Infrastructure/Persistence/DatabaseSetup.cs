using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Custodia.Infrastructure.Persistence;

public static class DatabaseSetup
{
    public const string PostgreSql = "PostgreSQL", SqlServer = "SqlServer";

    /// <summary>One build supports every provider; the deployment picks one with Database:Provider.</summary>
    public static IServiceCollection AddCustodiaDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IActor>(_ => new SystemActor());
        return services.AddDbContext<CustodiaDbContext>(options =>
        {
            var connection = configuration["Database:ConnectionString"];
            if (string.IsNullOrWhiteSpace(connection))
                throw new InvalidOperationException("Database:ConnectionString is not configured.");
            Use(options, configuration["Database:Provider"], connection);
        });
    }

    public static void Use(DbContextOptionsBuilder options, string? provider, string connection)
    {
        if (string.Equals(provider, PostgreSql, StringComparison.OrdinalIgnoreCase))
            options.UseNpgsql(connection, o => o.MigrationsAssembly("Custodia.Migrations.PostgreSql"));
        else if (string.Equals(provider, SqlServer, StringComparison.OrdinalIgnoreCase))
            options.UseSqlServer(connection, o => o.MigrationsAssembly("Custodia.Migrations.SqlServer"));
        else
            throw new InvalidOperationException(
                $"Database:Provider '{provider}' is not supported. Use {PostgreSql} or {SqlServer}.");
    }
}
