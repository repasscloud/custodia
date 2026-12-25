using Custodia.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;

namespace Custodia.Infrastructure.Persistence;

/// <summary>
/// MySQL and MariaDB. Two things differ from the other databases. Rights add up and nothing can be denied, so an account that
/// has any wider right is refused. And each GRANT is saved at once, so new rights are given before old ones are taken away.
/// </summary>
public static partial class AppAccount
{
    private sealed record TableRight(string Host, string Table, string Name, bool OnColumn);

    private static async Task GrantMySqlAsync(CustodiaDbContext db, string account, CancellationToken ct)
    {
        var at = account.LastIndexOf('@');
        var (user, host) = at < 0 ? (account, "%") : (account[..at], account[(at + 1)..]);
        var names = db.GetService<ISqlGenerationHelper>();
        var grantee = $"{names.DelimitIdentifier(user)}@{names.DelimitIdentifier(host)}";
        try
        {
            if (await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.user WHERE User = {user} AND Host = {host}", ct) == 0) throw Missing(account);
            // The server picks the account by where the API connects from, so every account with this name counts, not only this one.
            await RequireNothingWiderAsync(db, account, user, ct);

            var wanted = db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null).GroupBy(e => e.GetTableName()!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Any(e => AppendOnly.Contains(e.ClrType)) ? new[] { "SELECT", "INSERT" } : ["SELECT", "INSERT", "UPDATE", "DELETE"], StringComparer.OrdinalIgnoreCase);
            wanted[HistoryRepository.DefaultTableName] = ["SELECT"];
            // Rights outlive their table here, so a table that a release removes is covered too.
            string[] Allowed(string table) => wanted.TryGetValue(table, out var rights) ? rights : ["SELECT"];
            foreach (var (table, rights) in wanted)
                await RunAsync($"GRANT {string.Join(", ", rights)} ON {names.DelimitIdentifier(table)} TO {grantee}");
            // Taking a right from a table also takes it from the columns, and taking it twice is an error. So look again in between.
            foreach (var onColumn in new[] { false, true })
                foreach (var right in (await RightsAsync(db, user, ct)).Where(r => r.OnColumn == onColumn && r.Host == host && !Allowed(r.Table).Contains(r.Name)))
                    await RunAsync($"REVOKE {right.Name} ON {names.DelimitIdentifier(right.Table)} FROM {grantee}");

            var left = (await RightsAsync(db, user, ct)).FirstOrDefault(r => !Allowed(r.Table).Contains(r.Name));
            if (left is not null)
                throw new DomainException($"The database account '{user}@{left.Host}' still has the right {left.Name} on {left.Table}. Take that right away, then run the migrator again.");
        }
        catch (MySqlException e) when (e.ErrorCode is MySqlErrorCode.TableAccessDenied or MySqlErrorCode.ColumnAccessDenied or MySqlErrorCode.DatabaseAccessDenied or MySqlErrorCode.AccessDenied)
        {
            throw new DomainException("The migrator's database account cannot check or give the API's account its rights. It needs SELECT ON mysql.* and, on Custodia's database, ALL WITH GRANT OPTION.");
        }

        async Task RunAsync(string sql) => await db.Database.ExecuteSqlRawAsync(sql, ct);
    }

    private static Task<long> CountAsync(CustodiaDbContext db, FormattableString sql, CancellationToken ct) => db.Database.SqlQuery<long>(sql).SingleAsync(ct);

    private static async Task RequireNothingWiderAsync(CustodiaDbContext db, string account, string user, CancellationToken ct)
    {
        if (await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM DUAL WHERE SUBSTRING_INDEX(CURRENT_USER(), '@', 1) = {user}", ct) > 0) throw TooMuch(account);
        // Rights on the whole server, or on every table here. An account without a name gives its database rights to everybody.
        var (named, anyone) = ($"'{user}'@", "''@");
        if (await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM information_schema.user_privileges WHERE LEFT(grantee, CHAR_LENGTH({named})) = {named} AND privilege_type <> 'USAGE'", ct) > 0
            || await CountAsync(db, $"""
                SELECT COUNT(*) AS `Value` FROM information_schema.schema_privileges WHERE (LEFT(grantee, CHAR_LENGTH({named})) = {named} OR LEFT(grantee, 3) = {anyone})
                    AND DATABASE() LIKE table_schema AND privilege_type NOT IN ('USAGE', 'SELECT')
                """, ct) > 0
            || await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.proxies_priv WHERE User = {user}", ct) > 0)
            throw Wider(account);
        // What a role may do can change at any time, so the account must have none.
        var isMariaDb = (await db.Database.SqlQuery<string>($"SELECT VERSION() AS `Value`").SingleAsync(ct)).Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
        var roles = isMariaDb
            ? await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.roles_mapping WHERE User IN ({user}, 'PUBLIC')", ct)
                // Rights that every account has. Version 11.8 keeps them under this name, and information_schema leaves out those on the whole server.
                + await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.global_priv WHERE User = 'PUBLIC' AND JSON_VALUE(Priv, '$.access') <> 0", ct)
                + await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.tables_priv WHERE User = 'PUBLIC' AND DATABASE() LIKE Db", ct)
                + await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.db WHERE User = 'PUBLIC' AND DATABASE() LIKE Db", ct)
            : await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM mysql.role_edges WHERE TO_USER = {user}", ct)
                + await CountAsync(db, $"SELECT COUNT(*) AS `Value` FROM DUAL WHERE @@GLOBAL.mandatory_roles <> ''", ct);
        if (roles > 0) throw Wider(account);
    }

    /// <summary>Every right on a single table, or on a column of one, for every account with this name.</summary>
    private static async Task<List<TableRight>> RightsAsync(CustodiaDbContext db, string user, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT CONCAT_WS(CHAR(9), Host, Table_name, UPPER(Table_priv), '') AS `Value` FROM mysql.tables_priv WHERE User = {user} AND Db = DATABASE()
            UNION ALL SELECT CONCAT_WS(CHAR(9), Host, Table_name, UPPER(Column_priv), Column_name) FROM mysql.columns_priv WHERE User = {user} AND Db = DATABASE()
            """).ToListAsync(ct);
        return (from row in rows let part = row.Split('\t') from name in part[2].Split(',', StringSplitOptions.RemoveEmptyEntries)
                // Some are listed under another name than the one that REVOKE takes.
                let right = name switch { "GRANT" => "GRANT OPTION", "DELETE VERSIONING ROWS" => "DELETE HISTORY", _ => name }
                select new TableRight(part[0], part[1], part[3].Length == 0 ? right : $"{right} (`{part[3].Replace("`", "``")}`)", part[3].Length > 0)).ToList();
    }

    private static DomainException Wider(string account) => new(
        $"The database account '{account}', or another with the same name, has rights on the whole database or server, or through a role. " +
        "These databases cannot deny a right that was given that way, so it could change the schema or the history. Take those rights away: the migrator gives the account what it needs, table by table.");
}
