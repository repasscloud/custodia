using Custodia.Infrastructure.Persistence;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;
using Xunit;

[assembly: AssemblyFixture(typeof(Custodia.ApiTests.DatabaseServer))]

namespace Custodia.ApiTests;

/// <summary>
/// One database server for the whole run. CUSTODIA_TEST_PROVIDER=SqlServer switches engine.
/// CUSTODIA_TEST_CONNECTION uses a server that is already running, which saves starting one each time. Each run leaves its databases there.
/// </summary>
public sealed class DatabaseServer : IAsyncLifetime
{
    private IContainer? _container;
    private string _connection = "";
    public string Provider { get; } =
        Environment.GetEnvironmentVariable("CUSTODIA_TEST_PROVIDER") ?? DatabaseSetup.PostgreSql;

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("CUSTODIA_TEST_CONNECTION") is { Length: > 0 } running) _connection = running;
        else if (Provider == DatabaseSetup.SqlServer)
        {
            var sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
            _container = sql;
            await sql.StartAsync();
            _connection = sql.GetConnectionString();
        }
        else
        {
            // Every test class has its own database, and so its own connection pool. Together they need more than the usual 100.
            var postgres = new PostgreSqlBuilder("postgres:18-alpine").WithCommand("-c", "max_connections=500").Build();
            _container = postgres;
            await postgres.StartAsync();
            _connection = postgres.GetConnectionString();
        }
    }

    /// <summary>A fresh, migrated and seeded database, so test classes cannot affect each other.</summary>
    public async Task<TestDatabase> CreateAsync()
    {
        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = _connection };
        builder["Database"] = "t" + Guid.NewGuid().ToString("N");
        var database = new TestDatabase(Provider, builder.ConnectionString);
        await using var db = database.Open();
        await db.Database.MigrateAsync();
        database.OrganisationId = await Seeder.SeedAsync(db, "Test organisation", default);
        return database;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }
}

public sealed class TestDatabase(string provider, string connection)
{
    public string Provider => provider;
    public string Connection => connection;
    public Guid OrganisationId { get; set; }

    public CustodiaDbContext Open(IActor? actor = null)
    {
        var options = new DbContextOptionsBuilder<CustodiaDbContext>();
        DatabaseSetup.Use(options, provider, connection);
        return new CustodiaDbContext(options.Options, actor ?? new SystemActor(), TimeProvider.System);
    }
}
