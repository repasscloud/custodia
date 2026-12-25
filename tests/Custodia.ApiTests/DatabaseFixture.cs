using Custodia.Infrastructure.Persistence;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Testcontainers.MariaDb;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;
using Xunit;

[assembly: AssemblyFixture(typeof(Custodia.ApiTests.DatabaseServer))]

namespace Custodia.ApiTests;

/// <summary>
/// One database server for the whole run. CUSTODIA_TEST_PROVIDER=SqlServer, MySql or MariaDb switches engine.
/// CUSTODIA_TEST_CONNECTION, for an administrator, uses a server that is already running, which saves starting one each time. Each run leaves its databases there.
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
        else if (Provider == DatabaseSetup.MySql)
        {
            var mysql = new MySqlBuilder("mysql:8.4").WithUsername("root").WithCommand("--max-connections=500").Build();
            _container = mysql;
            await mysql.StartAsync();
            _connection = mysql.GetConnectionString();
        }
        else if (Provider == DatabaseSetup.MariaDb)
        {
            var mariadb = new MariaDbBuilder("mariadb:11.8").WithUsername("root").WithCommand("--max-connections=500").Build();
            _container = mariadb;
            await mariadb.StartAsync();
            _connection = mariadb.GetConnectionString();
        }
        else
        {
            // Every test class has its own database, and so its own connection pool. Together they need more than the usual 100.
            var postgres = new PostgreSqlBuilder("postgres:18-alpine").WithCommand("-c", "max_connections=500").Build();
            _container = postgres;
            await postgres.StartAsync();
            _connection = postgres.GetConnectionString();
        }
        if (IsMySqlFamily) await CreateOwnerAsync();
    }

    private bool IsMySqlFamily => Provider is DatabaseSetup.MySql or DatabaseSetup.MariaDb;

    /// <summary>The migrator's account, with the rights that docs/deployment.md asks for and no more, so that a missing one is noticed here.</summary>
    private async Task CreateOwnerAsync()
    {
        await using var connection = new MySqlConnection(_connection);
        await connection.OpenAsync();
        var owner = "owner_" + Guid.NewGuid().ToString("N")[..12];
        foreach (var sql in new[]
                 {
                     $"CREATE USER {owner} IDENTIFIED BY '{AccountPassword}'", $"CREATE USER {_account} IDENTIFIED BY '{AccountPassword}'",
                     $"GRANT ALL ON `t%`.* TO {owner} WITH GRANT OPTION", $"GRANT SELECT ON mysql.* TO {owner}",
                 })
            await new MySqlCommand(sql, connection).ExecuteNonQueryAsync();
        _administrator = _connection;
        _connection = new MySqlConnectionStringBuilder(_connection) { UserID = owner, Password = AccountPassword }.ConnectionString;
        _hasAccount = true;
    }

    private string? _administrator;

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
    /// <param name="empty">Leaves it for the test to create.</param>
    public async Task<TestDatabase> CreateAsync(bool empty = false)
    {
        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = _connection };
        builder["Database"] = "t" + Guid.NewGuid().ToString("N");
        string app = IsMySqlFamily ? new MySqlConnectionStringBuilder(builder.ConnectionString) { UserID = _account, Password = AccountPassword }.ConnectionString : Provider == DatabaseSetup.SqlServer
            ? new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(builder.ConnectionString) { UserID = _account, Password = AccountPassword }.ConnectionString
            : new Npgsql.NpgsqlConnectionStringBuilder(builder.ConnectionString) { Username = _account, Password = AccountPassword }.ConnectionString;
        var database = new TestDatabase(Provider, builder.ConnectionString, app, _account, _administrator);
        if (empty) return database;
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
/// <param name="administrator">For the server's own administrator, where that is not the owner.</param>
public sealed class TestDatabase(string provider, string connection, string appConnection, string appAccount, string? administrator = null)
{
    public string Provider => provider;
    public string Connection => connection;
    public string AppConnection => appConnection;
    public string AppAccount => appAccount;
    public Guid OrganisationId { get; set; }
    public bool IsMySqlFamily => provider is DatabaseSetup.MySql or DatabaseSetup.MariaDb;

    /// <summary>Runs SQL that only the server's administrator may, such as making a role.</summary>
    public async Task AsAdministratorAsync(string sql)
    {
        await using var db = Open();
        if (administrator is not null)
            db.Database.SetConnectionString(new MySqlConnectionStringBuilder(administrator) { Database = new MySqlConnectionStringBuilder(connection).Database }.ConnectionString);
        await db.Database.ExecuteSqlRawAsync(sql, TestContext.Current.CancellationToken);
    }

    public CustodiaDbContext Open(IActor? actor = null, bool asApp = false)
    {
        var options = new DbContextOptionsBuilder<CustodiaDbContext>();
        DatabaseSetup.Use(options, provider, asApp ? appConnection : connection);
        return new CustodiaDbContext(options.Options, actor ?? new SystemActor(), TimeProvider.System);
    }
}
