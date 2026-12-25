using System.Data.Common;
using System.Text.RegularExpressions;
using Custodia.Domain.Assets;
using Custodia.Domain.Audit;
using Custodia.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace Custodia.Infrastructure.Persistence;

/// <summary>
/// Gives the API's database account the rights it needs and no more: read and change data, never the schema. History
/// can be added to but not changed or deleted, so even a stolen API password cannot rewrite it. The migrator runs this
/// after every upgrade, with its own account, so new tables are always covered.
/// </summary>
public static partial class AppAccount
{
    private static readonly Type[] AppendOnly = [typeof(AuditEvent), typeof(AssetStatusChange)];

    public static async Task GrantAsync(CustodiaDbContext db, string account, CancellationToken ct)
    {
        if (!Name().IsMatch(account)) throw new DomainException("Database__AppAccount may hold letters, numbers, spaces and _ . @ \\ % - only.");
        if (db.Database.IsMySql())
        {
            await GrantMySqlAsync(db, account, ct);
            return;
        }
        var names = db.GetService<ISqlGenerationHelper>();
        var (user, postgres) = (names.DelimitIdentifier(account), db.Database.IsNpgsql());
        // All or nothing, so a server that is running never sees the moment between taking rights away and giving them.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await (postgres ? CheckPostgreSqlAsync(db, account, ct) : PrepareSqlServerAsync(db, account, user, ct));

        // PostgreSQL has more rights than these four, such as TRUNCATE.
        var everything = postgres ? "ALL" : "SELECT, INSERT, UPDATE, DELETE";
        async Task Run(string sql) => await db.Database.ExecuteSqlRawAsync(sql, ct);
        if (postgres) await Run($"GRANT USAGE ON SCHEMA public TO {user}");
        var tables = db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null)
            .GroupBy(e => names.DelimitIdentifier(e.GetTableName()!, e.GetSchema())).ToDictionary(g => g.Key, g => g.Any(e => AppendOnly.Contains(e.ClrType)));
        foreach (var (table, appendOnly) in tables)
        {
            await Run($"REVOKE {everything} ON {table} FROM {user}");
            await Run($"GRANT SELECT, INSERT{(appendOnly ? "" : ", UPDATE, DELETE")} ON {table} TO {user}");
            // On SQL Server this also wins over a role such as db_datawriter.
            if (appendOnly && !postgres) await Run($"DENY UPDATE, DELETE, ALTER ON {table} TO {user}");
        }
        var history = names.DelimitIdentifier(HistoryRepository.DefaultTableName);
        await Run($"REVOKE {everything} ON {history} FROM {user}");
        await Run($"GRANT SELECT ON {history} TO {user}");
        // Rights can also come from PUBLIC, another role or a single column, which taking them from this account's own list does not change.
        // SQL Server needs no check, because DENY wins over all of those.
        if (postgres)
            foreach (var table in tables.Where(t => t.Value).Select(t => t.Key).Append(history))
                if (await CanChangeAsync(db, account, table, ct))
                    throw new DomainException($"The database account '{account}' can still change {table}, through PUBLIC, another role or one column. Take that right away, then run the migrator again.");
        await transaction.CommitAsync(ct);
    }

    // Every role that the account belongs to counts, itself included. Even one it does not inherit from can be used, with SET ROLE.
    private static Task<bool> CanChangeAsync(CustodiaDbContext db, string account, string table, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT 1 FROM pg_roles r WHERE pg_has_role({account}, r.oid, 'MEMBER')
            AND (has_table_privilege(r.oid, {table}, 'DELETE, TRUNCATE') OR has_any_column_privilege(r.oid, {table}, 'UPDATE'))) AS "Value"
        """).SingleAsync(ct);

    private static async Task CheckPostgreSqlAsync(CustodiaDbContext db, string account, CancellationToken ct)
    {
        if (!await db.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = {account}) AS \"Value\"").SingleAsync(ct)) throw Missing(account);
        // Whoever owns the database, the schema or a table can change it, whichever account runs the migrator. pg_has_role is
        // also true for every superuser. Databases made before PostgreSQL 15 let every account create tables.
        if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM pg_roles r WHERE pg_has_role({account}, r.oid, 'MEMBER') AND has_schema_privilege(r.oid, 'public', 'CREATE')) OR EXISTS (
                    SELECT 1 FROM (
                        SELECT datdba AS owner FROM pg_database WHERE datname = current_database()
                        UNION SELECT nspowner FROM pg_namespace WHERE nspname = 'public'
                        UNION SELECT relowner FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p')
                        UNION SELECT oid FROM pg_roles WHERE rolname = current_user) o
                    WHERE pg_has_role({account}, o.owner, 'MEMBER')) AS "Value"
                """).SingleAsync(ct)) throw TooMuch(account);
    }

    private static async Task PrepareSqlServerAsync(CustodiaDbContext db, string account, string user, CancellationToken ct)
    {
        if (await db.Database.SqlQuery<bool>($"SELECT CAST(CASE WHEN SUSER_SNAME() = {account} OR USER_NAME() = {account} OR IS_SRVROLEMEMBER('sysadmin', {account}) = 1 THEN 1 ELSE 0 END AS bit) AS [Value]").SingleAsync(ct))
            throw TooMuch(account);
        if (!await db.Database.SqlQuery<bool>($"SELECT CAST(CASE WHEN DATABASE_PRINCIPAL_ID({account}) IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync(ct))
        {
            var create = $"CREATE USER {user} FOR LOGIN {user}";
            try { await db.Database.ExecuteSqlRawAsync(create, ct); }
            catch (DbException) { throw Missing(account); }
        }
        // After a restore on another server, the user in the database no longer belongs to the login of the same name.
        else if (await db.Database.SqlQuery<bool>($"SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.database_principals WHERE name = {account} AND type = 'S' AND SUSER_SID({account}) IS NOT NULL AND sid <> SUSER_SID({account})) THEN 1 ELSE 0 END AS bit) AS [Value]").SingleAsync(ct))
        {
            var relink = $"ALTER USER {user} WITH LOGIN = {user}";
            await db.Database.ExecuteSqlRawAsync(relink, ct);
        }
        // Asked as the account itself, so it counts rights from every role as well as its own.
        var tooMuch = await db.Database.SqlQuery<int>($"""
            EXECUTE AS USER = {account};
            SELECT COUNT(*) AS [Value] FROM (
                SELECT permission_name FROM fn_my_permissions(NULL, 'DATABASE')
                UNION ALL SELECT permission_name FROM fn_my_permissions('dbo', 'SCHEMA')
                UNION ALL SELECT p.permission_name FROM sys.tables t CROSS APPLY fn_my_permissions(QUOTENAME(SCHEMA_NAME(t.schema_id)) + '.' + QUOTENAME(t.name), 'OBJECT') p
            ) mine WHERE permission_name LIKE 'ALTER%' OR permission_name LIKE 'CREATE%' OR permission_name IN ('CONTROL', 'TAKE OWNERSHIP');
            REVERT;
            """).ToListAsync(ct);
        if (tooMuch[0] > 0) throw TooMuch(account);
    }

    private static DomainException Missing(string account) => new($"The database account '{account}' does not exist. Create it first, then run the migrator again.");
    private static DomainException TooMuch(string account) =>
        new($"The database account '{account}' can change the schema. The API needs a separate account that owns nothing and has no administrator role.");

    [GeneratedRegex(@"^[\w .@\\%-]{1,128}$")]
    private static partial Regex Name();
}
