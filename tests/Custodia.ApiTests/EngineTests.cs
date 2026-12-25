using Custodia.Domain.Access;
using Custodia.Domain.Common;
using Custodia.Domain.Importing;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>What Custodia expects of every database, where they differ unless told otherwise.</summary>
public sealed class EngineTests(DatabaseServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<User> AddUserAsync(TestDatabase database, string name, string? externalId = null, string issuer = "https://id.example.com")
    {
        await using var db = database.Open();
        var user = externalId is null ? new User(database.OrganisationId, name, name, "x") : User.FromProvider(database.OrganisationId, name, name, issuer, externalId);
        user.RoleId = (await db.Roles.FirstAsync(Ct)).Id;
        db.Add(user);
        await db.SaveChangesAsync(Ct);
        return user;
    }

    [Fact]
    public async Task Times_come_back_in_UTC_and_exact_to_a_microsecond()
    {
        var database = await server.CreateAsync();
        var user = await AddUserAsync(database, "clock");
        var at = new DateTimeOffset(2026, 12, 26, 9, 10, 11, TimeSpan.FromHours(10.5)).AddTicks(1234560);
        await using var db = database.Open();
        var jobs = Enumerable.Range(0, 3).Select(i => new ImportJob(database.OrganisationId, $"{i}.csv", user.Id, at.AddTicks(10 * i), null)).ToList();
        db.AddRange(jobs[2], jobs[0], jobs[1]);
        await db.SaveChangesAsync(Ct);
        var saved = await db.ImportJobs.AsNoTracking().OrderBy(j => j.CreatedAt).Select(j => new { j.Id, j.CreatedAt }).ToListAsync(Ct);
        Assert.Equal(jobs.Select(j => j.Id), saved.Select(j => j.Id));
        Assert.Equal((at.UtcDateTime, TimeSpan.Zero), (saved[0].CreatedAt.UtcDateTime, saved[0].CreatedAt.Offset));
        // The database's own clock, which decides who holds a seat.
        var now = await db.Organisations.Select(_ => DateTimeOffset.UtcNow).SingleAsync(Ct);
        Assert.InRange((now - DateTimeOffset.UtcNow).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Accents_and_emoji_are_kept_and_make_a_different_name()
    {
        var database = await server.CreateAsync();
        await using var db = database.Open();
        // SQL Server's usual rules know neither emoji, so names of one emoji each are the same to it.
        string[] names = ["Zoe", "Zoë", "資産", "📷", .. database.Provider == DatabaseSetup.SqlServer ? Array.Empty<string>() : ["🎥"]];
        foreach (var name in names) db.Add(new ImportPreset(database.OrganisationId, name, "{}"));
        await db.SaveChangesAsync(Ct);
        db.Add(new Person(database.OrganisationId, "Éloïse 🎥"));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        Assert.Equal("Éloïse 🎥", (await db.People.SingleAsync(p => p.Name.ToUpper().Contains("éloïse 🎥".ToUpperInvariant()), Ct)).Name);
        Assert.Equal("📷", (await db.ImportPresets.SingleAsync(p => p.Name == "📷", Ct)).Name);
    }

    [Fact]
    public async Task The_longest_indexed_values_fit_and_identities_differ_by_case()
    {
        var database = await server.CreateAsync();
        var (issuer, id) = ("https://" + new string('漢', 242), new string('漢', 254));
        await AddUserAsync(database, "one", id + "a", issuer);
        await AddUserAsync(database, "two", id + "A", issuer);
        await Assert.ThrowsAsync<DbUpdateException>(() => AddUserAsync(database, "three", id + "a", issuer));
        await using var db = database.Open();
        Assert.Equal("one", (await db.Users.SingleAsync(u => u.ExternalIssuer == issuer && u.ExternalId == id + "a", Ct)).UserName);
    }

    [Fact]
    public async Task Text_that_is_too_long_is_refused_and_never_cut()
    {
        var database = await server.CreateAsync();
        await using var db = database.Open();
        db.Add(new ImportPreset(database.OrganisationId, "Cut", "{}"));
        await db.SaveChangesAsync(Ct);
        await Assert.ThrowsAnyAsync<Exception>(() => db.ImportPresets.ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, new string('x', 101)), Ct));
        Assert.Equal("Cut", (await db.ImportPresets.AsNoTracking().SingleAsync(Ct)).Name);
    }

    [Fact]
    public async Task A_transaction_sees_what_others_save_while_it_runs()
    {
        var database = await server.CreateAsync();
        await using var first = database.Open();
        await using var second = database.Open();
        await using var transaction = await first.Database.BeginTransactionAsync(Ct);
        Assert.Equal(0, await first.People.CountAsync(Ct));
        second.Add(new Person(database.OrganisationId, "Later"));
        await second.SaveChangesAsync(Ct);
        Assert.Equal(1, await first.People.CountAsync(Ct));
    }

    [Theory]
    [InlineData(false, "8.4.13", null)]
    [InlineData(false, "8.4.3-3", null)] // Percona's build of MySQL
    [InlineData(false, "9.5.0", "tested on MySQL 8.4")]
    [InlineData(true, "11.8.10-MariaDB-ubu2404", null)]
    [InlineData(true, "12.1.2-MariaDB", "tested on MariaDB 11.8")]
    public void Tested_servers_are_accepted_and_newer_ones_with_a_warning(bool mariaDb, string version, string? warning)
    {
        var said = DatabaseEngine.Check(mariaDb, version, "STRICT_TRANS_TABLES,NO_ZERO_DATE", "InnoDB");
        if (warning is null) Assert.Null(said); else Assert.Contains(warning, said);
    }

    [Theory]
    [InlineData(false, "11.8.10-MariaDB", "STRICT_TRANS_TABLES", "InnoDB", "the server is MariaDB")]
    [InlineData(true, "8.4.13", "STRICT_TRANS_TABLES", "InnoDB", "the server is MySQL")]
    [InlineData(false, "8.0.46", "STRICT_TRANS_TABLES", "InnoDB", "needs MySQL 8.4")]
    [InlineData(true, "10.11.9-MariaDB", "STRICT_TRANS_TABLES", "InnoDB", "needs MariaDB 11.8")]
    [InlineData(false, "nonsense", "STRICT_TRANS_TABLES", "InnoDB", "needs MySQL 8.4")]
    [InlineData(false, "8.4.13", "NO_ENGINE_SUBSTITUTION", "InnoDB", "STRICT_TRANS_TABLES")]
    [InlineData(true, "11.8.10-MariaDB", "STRICT_ALL_TABLES", "Aria", "must be InnoDB")]
    public void Other_servers_and_unsafe_settings_are_refused(bool mariaDb, string version, string sqlMode, string storage, string problem) =>
        Assert.Contains(problem, Assert.Throws<DomainException>(() => DatabaseEngine.Check(mariaDb, version, sqlMode, storage)).Message);

    [Fact]
    public async Task The_real_server_is_recognised_and_the_wrong_setting_refused()
    {
        var database = await server.CreateAsync();
        await using var db = database.Open(asApp: true);
        Assert.Null(await DatabaseEngine.CheckAsync(db, database.Provider, Ct));
        if (!database.IsMySqlFamily) return;
        var wrong = database.Provider == DatabaseSetup.MySql ? DatabaseSetup.MariaDb : DatabaseSetup.MySql;
        Assert.Contains("Correct the setting", (await Assert.ThrowsAsync<DomainException>(() => DatabaseEngine.CheckAsync(db, wrong, Ct))).Message);
    }
}
