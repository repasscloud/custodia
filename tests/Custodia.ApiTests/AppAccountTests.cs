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
    private static string Quote(TestDatabase database, string name) => database.Provider == DatabaseSetup.SqlServer ? $"[{name}]" : $"\"{name}\"";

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
        var tooWide = database.Provider == DatabaseSetup.SqlServer ? $"ALTER ROLE db_datawriter ADD MEMBER [{database.AppAccount}]"
            : $"GRANT ALL ON ALL TABLES IN SCHEMA public TO \"{database.AppAccount}\"";
        await owner.Database.ExecuteSqlRawAsync(tooWide, Ct);
        await AppAccount.GrantAsync(owner, database.AppAccount, Ct);
        await using var app = database.Open(asApp: true);
        var delete = $"DELETE FROM {Quote(database, "AuditEvents")}";
        Assert.IsAssignableFrom<DbException>(await Record.ExceptionAsync(() => app.Database.ExecuteSqlRawAsync(delete, Ct)));
    }

    [Fact]
    public async Task An_account_that_is_missing_or_too_powerful_is_refused()
    {
        var database = await server.CreateAsync();
        await using var owner = database.Open();
        var self = database.Provider == DatabaseSetup.SqlServer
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
