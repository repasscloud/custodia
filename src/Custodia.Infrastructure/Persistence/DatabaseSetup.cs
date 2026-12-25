using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Custodia.Infrastructure.Persistence;

public static class DatabaseSetup
{
    public const string PostgreSql = "PostgreSQL", SqlServer = "SqlServer", MySql = "MySql", MariaDb = "MariaDb";

    /// <summary>The oldest versions that Custodia accepts. They also choose the SQL that is written, so nothing connects just to ask.</summary>
    public static readonly ServerVersion OldestMySql = new MySqlServerVersion(new Version(8, 4, 0)), OldestMariaDb = new MariaDbServerVersion(new Version(11, 8, 0));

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
        else if (string.Equals(provider, MySql, StringComparison.OrdinalIgnoreCase))
            UseMySqlFamily(options, connection, OldestMySql);
        else if (string.Equals(provider, MariaDb, StringComparison.OrdinalIgnoreCase))
            UseMySqlFamily(options, connection, OldestMariaDb);
        else
            throw new InvalidOperationException(
                $"Database:Provider '{provider}' is not supported. Use {PostgreSql}, {SqlServer}, {MySql} or {MariaDb}.");
    }

    // One set of migrations: both databases get the same tables, and both run every test.
    private static void UseMySqlFamily(DbContextOptionsBuilder options, string connection, ServerVersion version) => options
        .UseMySql(connection, version, o => o.MigrationsAssembly("Custodia.Migrations.MySql"))
        .AddInterceptors(ReadCommitted.Instance);
}
