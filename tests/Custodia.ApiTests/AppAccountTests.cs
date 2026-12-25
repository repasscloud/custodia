using System.Data.Common;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>What the API's database account cannot do. That it can do everything it needs is shown by every other API test.</summary>
public sealed class AppAccountTests(DatabaseServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Quote(TestDatabase database, string name) => database.IsMySqlFamily ? $"`{name}`" : database.Provider == DatabaseSetup.SqlServer ? $"[{name}]" : $"\"{name}\"";

    [Fact]
    public async Task It_cannot_change_the_schema_or_rewrite_history()
    {
        var database = await server.CreateAsync();
        await using var app = database.Open(asApp: true);
        app.Audit(database.OrganisationId, "tested", "Test", Guid.NewGuid());
        await app.SaveChangesAsync(Ct);
        Assert.NotEmpty(await app.AuditEvents.ToListAsync(Ct));

        string Q(string name) => Quote(database, name);
        foreach (var sql in new[]
                 {
                     $"UPDATE {Q("AuditEvents")} SET {Q("ActorName")} = 'x'", $"DELETE FROM {Q("AuditEvents")}", $"DELETE FROM {Q("AssetStatusChanges")}",
                     $"DELETE FROM {Q("__EFMigrationsHistory")}", $"CREATE TABLE {Q("Extra")} (id int)", $"DROP TABLE {Q("Assets")}",
                     $"ALTER TABLE {Q("Assets")} ADD {Q("Extra")} int", $"TRUNCATE TABLE {Q("Loans")}",
                 })
        {
            var error = await Record.ExceptionAsync(() => app.Database.ExecuteSqlRawAsync(sql, Ct));
            Assert.True(error is DbException, $"Allowed: {sql}");
        }
        await using var owner = database.Open();
        Assert.NotEmpty(await owner.AuditEvents.ToListAsync(Ct));
    }

    [Fact]
    public async Task Rights_given_by_hand_do_not_open_the_history_after_the_next_upgrade()
    {
        var database = await server.CreateAsync();
        await using var owner = database.Open();
        owner.Audit(database.OrganisationId, "tested", "Test", Guid.NewGuid());
        await owner.SaveChangesAsync(Ct);
        var account = Quote(database, database.AppAccount);
        string[] tooWide = database.IsMySqlFamily
            ? [$"GRANT ALL ON AuditEvents TO {account}", $"GRANT DELETE ON AssetStatusChanges TO {account}", $"GRANT UPDATE (ActorName) ON AuditEvents TO {account}", $"GRANT DELETE, DROP ON __EFMigrationsHistory TO {account}"]
            : database.Provider == DatabaseSetup.SqlServer ? [$"ALTER ROLE db_datawriter ADD MEMBER {account}"] : [$"GRANT ALL ON ALL TABLES IN SCHEMA public TO {account}"];
        foreach (var sql in tooWide) await owner.Database.ExecuteSqlRawAsync(sql, Ct);
        await AppAccount.GrantAsync(owner, database.AppAccount, Ct);
        await using var app = database.Open(asApp: true);
        foreach (var verb in new[] { "DELETE FROM", "TRUNCATE TABLE", "UPDATE" })
            foreach (var table in new[] { "AuditEvents", "AssetStatusChanges", "__EFMigrationsHistory" })
            {
                // On SQL Server, a role that the customer added by hand still covers EF's own table.
                if (table[0] == '_' && database.Provider == DatabaseSetup.SqlServer && verb[0] == 'D') continue;
                if (verb == "UPDATE" && table != "AuditEvents") continue;
                var sql = $"{verb} {Quote(database, table)}" + (verb == "UPDATE" ? $" SET {Quote(database, "ActorName")} = 'x'" : "");
                var error = await Record.ExceptionAsync(() => app.Database.ExecuteSqlRawAsync(sql, Ct));
                Assert.True(error is DbException, $"Allowed: {sql}");
            }
    }

    [Fact]
    public async Task An_account_that_can_change_the_schema_some_other_way_is_refused()
    {
        var database = await server.CreateAsync();
        await using var owner = database.Open();
        // These rights reach the whole server, and the usual account is shared with tests that run at the same time and would be refused too.
        var user = database.IsMySqlFamily ? "own_" + Guid.NewGuid().ToString("N")[..12] : database.AppAccount;
        var account = Quote(database, user);
        if (database.IsMySqlFamily) await database.AsAdministratorAsync($"CREATE USER {account}");
        var other = "other_" + Guid.NewGuid().ToString("N")[..12];
        var name = new DbConnectionStringBuilder { ConnectionString = database.Connection }["Database"].ToString();
        (string Give, string Take)[] ways = database.IsMySqlFamily
            ?
            [
                ($"GRANT ALL ON `{name}`.* TO {account}", $"REVOKE ALL ON `{name}`.* FROM {account}"),
                ($"GRANT DELETE ON `{name}`.* TO {account}", $"REVOKE DELETE ON `{name}`.* FROM {account}"),
                ($"GRANT ALTER ON `{name![..12]}%`.* TO {account}", $"REVOKE ALTER ON `{name[..12]}%`.* FROM {account}"),
                ($"GRANT CREATE ON *.* TO {account}", $"REVOKE CREATE ON *.* FROM {account}"),
                .. database.Provider == DatabaseSetup.MySql ? new[] { ($"GRANT ROLE_ADMIN ON *.* TO {account}", $"REVOKE ROLE_ADMIN ON *.* FROM {account}") } : [],
                ($"CREATE ROLE {other}; GRANT {other} TO {account}", $"DROP ROLE {other}"),
                .. database.Provider == DatabaseSetup.MariaDb ? new[] { ($"GRANT DELETE ON `{name}`.* TO PUBLIC", $"REVOKE DELETE ON `{name}`.* FROM PUBLIC"), ("GRANT DELETE ON AuditEvents TO PUBLIC", "REVOKE DELETE ON AuditEvents FROM PUBLIC") } : [],
                // An account without a name gives its rights on a database to everybody.
                ($"CREATE USER ''@'10.0.0.2'; GRANT DELETE ON `{name}`.* TO ''@'10.0.0.2'", "DROP USER ''@'10.0.0.2'"),
                // The same name from another place is another account, and the server chooses between them.
                ($"CREATE USER {account}@'10.0.0.1'; GRANT DELETE ON AuditEvents TO {account}@'10.0.0.1'", $"DROP USER {account}@'10.0.0.1'"),
                ($"CREATE USER {account}@'10.0.0.1'; GRANT DROP ON `{name}`.* TO {account}@'10.0.0.1'", $"DROP USER {account}@'10.0.0.1'"),
            ]
            : database.Provider == DatabaseSetup.SqlServer
            ?
            [
                ($"ALTER ROLE db_ddladmin ADD MEMBER {account}", $"ALTER ROLE db_ddladmin DROP MEMBER {account}"),
                ($"ALTER ROLE db_securityadmin ADD MEMBER {account}", $"ALTER ROLE db_securityadmin DROP MEMBER {account}"),
                ($"GRANT ALTER ON dbo.Assets TO {account}", $"REVOKE ALTER ON dbo.Assets FROM {account}"),
                ($"GRANT CONTROL ON SCHEMA::dbo TO {account}", $"REVOKE CONTROL ON SCHEMA::dbo FROM {account}"),
                ($"GRANT CREATE TABLE TO {account}", $"REVOKE CREATE TABLE FROM {account}"),
                ($"CREATE ROLE helpers; GRANT ALTER ON dbo.Loans TO helpers; ALTER ROLE helpers ADD MEMBER {account}", $"ALTER ROLE helpers DROP MEMBER {account}"),
            ]
            :
            [
                ($"ALTER DATABASE \"{name}\" OWNER TO {account}", $"ALTER DATABASE \"{name}\" OWNER TO CURRENT_USER"),
                ($"ALTER TABLE \"Loans\" OWNER TO {account}", "ALTER TABLE \"Loans\" OWNER TO CURRENT_USER"),
                ("GRANT CREATE ON SCHEMA public TO PUBLIC", "REVOKE CREATE ON SCHEMA public FROM PUBLIC"),
                ("GRANT TRUNCATE ON \"AuditEvents\" TO PUBLIC", "REVOKE ALL ON \"AuditEvents\" FROM PUBLIC"),
                ("GRANT UPDATE (\"ActorName\") ON \"AuditEvents\" TO PUBLIC", "REVOKE ALL (\"ActorName\") ON \"AuditEvents\" FROM PUBLIC"),
                // Not inherited, but the account can switch to the role and use it.
                ($"CREATE ROLE {database.AppAccount}_w; GRANT DELETE ON \"AuditEvents\" TO {database.AppAccount}_w; GRANT {database.AppAccount}_w TO {account} WITH INHERIT FALSE, SET TRUE",
                    $"REVOKE {database.AppAccount}_w FROM {account}"),
                ($"CREATE ROLE {database.AppAccount}_c; GRANT CREATE ON SCHEMA public TO {database.AppAccount}_c; GRANT {database.AppAccount}_c TO {account} WITH INHERIT FALSE, SET TRUE",
                    $"REVOKE {database.AppAccount}_c FROM {account}"),
            ];
        var accepted = new List<string>();
        foreach (var (give, take) in ways)
        {
            await database.AsAdministratorAsync(give);
            var error = await Record.ExceptionAsync(() => AppAccount.GrantAsync(owner, user, Ct));
            if (error is not DomainException) accepted.Add(give);
            await database.AsAdministratorAsync(take);
            await AppAccount.GrantAsync(owner, user, Ct);
        }
        Assert.True(accepted.Count == 0, "Accepted after:\n" + string.Join("\n", accepted));
    }

    [Fact]
    public async Task An_account_that_is_missing_or_too_powerful_is_refused()
    {
        var database = await server.CreateAsync();
        await using var owner = database.Open();
        var self = database.IsMySqlFamily ? await owner.Database.SqlQuery<string>($"SELECT CURRENT_USER() AS `Value`").SingleAsync(Ct) : database.Provider == DatabaseSetup.SqlServer
            ? await owner.Database.SqlQuery<string>($"SELECT SUSER_SNAME() AS [Value]").SingleAsync(Ct)
            : await owner.Database.SqlQuery<string>($"SELECT current_user::text AS \"Value\"").SingleAsync(Ct);
        Assert.Contains("can change the schema", (await Assert.ThrowsAsync<DomainException>(() => AppAccount.GrantAsync(owner, self, Ct))).Message);
        Assert.Contains("does not exist", (await Assert.ThrowsAsync<DomainException>(() => AppAccount.GrantAsync(owner, "nobody", Ct))).Message);
        Assert.Contains("letters", (await Assert.ThrowsAsync<DomainException>(() => AppAccount.GrantAsync(owner, "x\"; DROP", Ct))).Message);
        // A refusal takes nothing away from the account that is in use.
        await using var app = database.Open(asApp: true);
        Assert.NotEmpty(await app.AssetStatuses.ToListAsync(Ct));
    }
}
