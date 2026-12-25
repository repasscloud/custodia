using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Custodia.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySqlConnector;

namespace Custodia.Infrastructure.Persistence;

/// <summary>
/// MySQL and MariaDB speak the same protocol, so a wrong Database:Provider would connect, and fail much later or not at all.
/// This asks the server what it is before anything is changed. The other databases refuse a wrong provider by themselves.
/// </summary>
public static partial class DatabaseEngine
{
    /// <summary>Throws if this is not the server that was configured. Returns a warning for one that should work but is not tested.</summary>
    /// <param name="provider">Database:Provider, as configured.</param>
    public static async Task<string?> CheckAsync(CustodiaDbContext db, string? provider, CancellationToken ct)
    {
        if (!db.Database.IsMySql()) return null;
        // Without the database's name, because the migrator may be about to create it.
        var settings = new MySqlConnectionStringBuilder(db.Database.GetConnectionString()!) { Database = "" };
        await using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("SELECT VERSION(), @@sql_mode, @@default_storage_engine", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return Check(string.Equals(provider, DatabaseSetup.MariaDb, StringComparison.OrdinalIgnoreCase), reader.GetString(0), reader.GetString(1), reader.GetString(2));
    }

    internal static string? Check(bool wantsMariaDb, string version, string sqlMode, string storageEngine)
    {
        var (name, oldest) = wantsMariaDb ? ("MariaDB", DatabaseSetup.OldestMariaDb.Version) : ("MySQL", DatabaseSetup.OldestMySql.Version);
        var isMariaDb = version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
        if (isMariaDb != wantsMariaDb)
            throw new DomainException($"Database__Provider is {(wantsMariaDb ? DatabaseSetup.MariaDb : DatabaseSetup.MySql)}, but the server is {(isMariaDb ? "MariaDB" : "MySQL")} {version}. Correct the setting. Changing it does not move data from one database to another.");
        var found = Version.TryParse(Numbers().Match(version).Value, out var parsed) ? parsed : new Version(0, 0);
        if (found < oldest) throw new DomainException($"The server is {name} {version}. Custodia needs {name} {oldest.ToString(2)} or newer.");
        // Without strict mode these servers cut off text that is too long and carry on, so data would be lost without a word.
        if (!sqlMode.Contains("STRICT_TRANS_TABLES", StringComparison.OrdinalIgnoreCase) && !sqlMode.Contains("STRICT_ALL_TABLES", StringComparison.OrdinalIgnoreCase))
            throw new DomainException("The database server's sql_mode must include STRICT_TRANS_TABLES, which is the usual setting. Without it, values that are too long are cut off.");
        if (!storageEngine.Equals("InnoDB", StringComparison.OrdinalIgnoreCase))
            throw new DomainException($"The database server's default_storage_engine must be InnoDB, not {storageEngine}. Others have no transactions.");
        return found.Major == oldest.Major && found.Minor == oldest.Minor ? null : $"The server is {name} {version}. Custodia is tested on {name} {oldest.ToString(2)}.";
    }

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?")]
    private static partial Regex Numbers();
}

/// <summary>
/// MySQL and MariaDB show a transaction the data as it was at its first read, even after waiting for another to finish. Custodia's
/// rules are written for what PostgreSQL and SQL Server do unless asked otherwise: every read sees what is saved by then.
/// </summary>
internal sealed class ReadCommitted : DbTransactionInterceptor
{
    public static readonly ReadCommitted Instance = new();

    public override InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result) =>
        eventData.IsolationLevel == IsolationLevel.Unspecified ? InterceptionResult<DbTransaction>.SuppressWithResult(connection.BeginTransaction(IsolationLevel.ReadCommitted)) : result;

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken ct = default) =>
        eventData.IsolationLevel == IsolationLevel.Unspecified ? InterceptionResult<DbTransaction>.SuppressWithResult(await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)) : result;
}
