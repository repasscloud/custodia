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

    private readonly string _account = "app_" + Guid.NewGuid().ToString("N")[..12];
    private const string AccountPassword = "Test-only-1234";
    private readonly SemaphoreSlim _once = new(1);
    private bool _hasAccount;

    /// <summary>The API's own account, made the way a customer would. Every API test runs with it, which proves that its rights are enough.</summary>
    private async Task CreateAccountAsync(CustodiaDbContext db)
    {
        await _once.WaitAsync();
        try
        {
            if (_hasAccount) return;
            var sql = Provider == DatabaseSetup.SqlServer ? $"CREATE LOGIN [{_account}] WITH PASSWORD = '{AccountPassword}'" : $"CREATE ROLE {_account} LOGIN PASSWORD '{AccountPassword}'";
            await db.Database.ExecuteSqlRawAsync(sql);
            _hasAccount = true;
        }
        finally { _once.Release(); }
    }

    /// <summary>A fresh, migrated and seeded database, so test classes cannot affect each other.</summary>
    public async Task<TestDatabase> CreateAsync()
    {
        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = _connection };
        builder["Database"] = "t" + Guid.NewGuid().ToString("N");
        string app = Provider == DatabaseSetup.SqlServer
            ? new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(builder.ConnectionString) { UserID = _account, Password = AccountPassword }.ConnectionString
            : new Npgsql.NpgsqlConnectionStringBuilder(builder.ConnectionString) { Username = _account, Password = AccountPassword }.ConnectionString;
        var database = new TestDatabase(Provider, builder.ConnectionString, app, _account);
        await using var db = database.Open();
        await db.Database.MigrateAsync();
        database.OrganisationId = await Seeder.SeedAsync(db, "Test organisation", default);
        await CreateAccountAsync(db);
        await AppAccount.GrantAsync(db, _account, default);
        return database;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }
}

/// <param name="connection">For the account that owns the schema.</param>
/// <param name="appConnection">For the API's account.</param>
public sealed class TestDatabase(string provider, string connection, string appConnection, string appAccount)
{
    public string Provider => provider;
    public string Connection => connection;
    public string AppConnection => appConnection;
    public string AppAccount => appAccount;
    public Guid OrganisationId { get; set; }

    public CustodiaDbContext Open(IActor? actor = null, bool asApp = false)
    {
        var options = new DbContextOptionsBuilder<CustodiaDbContext>();
        DatabaseSetup.Use(options, provider, asApp ? appConnection : connection);
        return new CustodiaDbContext(options.Options, actor ?? new SystemActor(), TimeProvider.System);
    }
}
