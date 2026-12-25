using Custodia.Domain.Access;
using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Access;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class PersistenceTests(DatabaseServer server) : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private Guid _category;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await server.CreateAsync();
        await using var db = _database.Open();
        var category = new AssetCategory(_database.OrganisationId, "Laptop");
        db.Add(category);
        await db.SaveChangesAsync();
        _category = category.Id;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Asset> AddAsset(string tag)
    {
        await using var db = _database.Open();
        var status = await db.AssetStatuses.SingleAsync(s => s.Name == "Available", Ct);
        var asset = new Asset(_database.OrganisationId, tag, "Laptop", _category, status.Id, DateTimeOffset.UtcNow);
        db.Add(asset);
        await db.SaveChangesAsync(Ct);
        return asset;
    }

    [Fact]
    public async Task Migrations_match_the_model()
    {
        await using var db = _database.Open();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(15, await db.AssetStatuses.CountAsync(Ct));
        Assert.Equal(8, await db.Roles.CountAsync(Ct));
    }

    [Fact]
    public async Task Seeding_twice_changes_nothing()
    {
        await using var db = _database.Open();
        await Infrastructure.Persistence.Seeder.SeedAsync(db, "Other", Ct);
        Assert.Equal("Test organisation", (await db.Organisations.SingleAsync(Ct)).Name);
        Assert.Equal(15, await db.AssetStatuses.CountAsync(Ct));
    }

    [Fact]
    public async Task Asset_tags_are_unique_ignoring_case()
    {
        await AddAsset("LT-1");
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsset("lt-1"));
    }

    [Fact]
    public async Task Second_editor_gets_a_conflict_instead_of_overwriting()
    {
        var id = (await AddAsset("LT-2")).Id;
        await using var first = _database.Open();
        await using var second = _database.Open();
        var a = await first.Assets.SingleAsync(x => x.Id == id, Ct);
        var b = await second.Assets.SingleAsync(x => x.Id == id, Ct);
        a.Rename("First");
        b.Rename("Second");
        await first.SaveChangesAsync(Ct);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
        Assert.Equal(2, a.Version);
    }

    [Fact]
    public async Task Update_is_audited_with_old_and_new_values()
    {
        var id = (await AddAsset("LT-3")).Id;
        await using var db = _database.Open();
        (await db.Assets.SingleAsync(x => x.Id == id, Ct)).Rename("Renamed");
        await db.SaveChangesAsync(Ct);
        var audit = await db.AuditEvents.SingleAsync(e => e.RecordId == id && e.Action == "updated", Ct);
        Assert.Equal("""{"Name":["Laptop","Renamed"]}""", audit.ChangesJson);
    }

    [Fact]
    public async Task Saving_without_a_real_change_writes_no_history()
    {
        var id = (await AddAsset("LT-4")).Id;
        await using var db = _database.Open();
        var asset = await db.Assets.SingleAsync(x => x.Id == id, Ct);
        asset.Rename("Laptop");
        await db.SaveChangesAsync(Ct);
        Assert.Equal(1, asset.Version);
        Assert.False(await db.AuditEvents.AnyAsync(e => e.RecordId == id && e.Action == "updated", Ct));
    }

    [Fact]
    public async Task Audit_history_cannot_be_changed_or_deleted()
    {
        await AddAsset("LT-5");
        await using var db = _database.Open();
        db.Remove(await db.AuditEvents.FirstAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Unique_custom_field_is_enforced_but_other_fields_may_repeat()
    {
        var one = await AddAsset("LT-6");
        var two = await AddAsset("LT-7");
        await using var db = _database.Open();
        var unique = new CustomFieldDefinition(_database.OrganisationId, _category, "MAC", CustomFieldType.Text) { IsUnique = true };
        var plain = new CustomFieldDefinition(_database.OrganisationId, _category, "RAM", CustomFieldType.Text);
        db.AddRange(unique, plain);
        db.AddRange(new CustomFieldValue(one.Id, plain, "16"), new CustomFieldValue(two.Id, plain, "16"),
            new CustomFieldValue(one.Id, unique, "aa:bb"));
        await db.SaveChangesAsync(Ct);
        db.Add(new CustomFieldValue(two.Id, unique, "AA:BB"));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Changing_a_custom_field_is_a_new_audited_version_of_the_asset()
    {
        var id = (await AddAsset("LT-8")).Id;
        await using var db = _database.Open();
        var field = new CustomFieldDefinition(_database.OrganisationId, _category, "RAM", CustomFieldType.Integer);
        db.Add(field);
        var asset = await db.Assets.SingleAsync(x => x.Id == id, Ct);
        db.Add(new CustomFieldValue(id, field, "16"));
        await db.SaveChangesAsync(Ct);
        Assert.Equal(2, asset.Version);
        var audit = await db.AuditEvents.SingleAsync(e => e.RecordId == id && e.Action == "updated", Ct);
        Assert.Equal($$"""{"field:{{field.Id}}":[null,"16"]}""", audit.ChangesJson);
    }

    [Fact]
    public async Task Referenced_records_cannot_be_deleted()
    {
        await AddAsset("LT-9");
        await using var db = _database.Open();
        db.Remove(await db.AssetCategories.SingleAsync(c => c.Id == _category, Ct));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task First_administrator_is_created_once()
    {
        await using var db = _database.Open();
        await FirstAdministrator.CreateAsync(db, "First-Admin", ApiFixture.Password, Ct);
        var user = await db.Users.SingleAsync(Ct);
        Assert.True(PasswordHasher.Verify(ApiFixture.Password, user.PasswordHash));
        await Assert.ThrowsAsync<DomainException>(() => FirstAdministrator.CreateAsync(db, "Second", ApiFixture.Password, Ct));
    }

    [Fact]
    public async Task A_locked_out_administrator_gets_a_new_password_on_the_server_and_nobody_else_does()
    {
        const string changed = "another-long-password";
        await using var db = _database.Open();
        await FirstAdministrator.CreateAsync(db, "First-Admin", ApiFixture.Password, Ct);
        var user = await db.Users.SingleAsync(Ct);
        user.RecordFailedSignIn(DateTimeOffset.UtcNow, 1, TimeSpan.FromHours(1));
        db.Add(new UserSession(user.Id, new string('x', 64), "Lost laptop", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1)));
        var viewer = new User(user.OrganisationId, "viewer", "Viewer", PasswordHasher.Hash(ApiFixture.Password)) { RoleId = (await db.Roles.SingleAsync(r => r.Name == "Read-only User", Ct)).Id };
        var external = User.FromProvider(user.OrganisationId, "external", "External", "https://id.example.com", "1");
        external.RoleId = user.RoleId;
        db.AddRange(viewer, external);
        await db.SaveChangesAsync(Ct);

        await Assert.ThrowsAsync<DomainException>(() => FirstAdministrator.ResetPasswordAsync(db, "first-admin", "short", Ct));
        foreach (var refused in new[] { "viewer", "external", "nobody" })
            await Assert.ThrowsAsync<DomainException>(() => FirstAdministrator.ResetPasswordAsync(db, refused, changed, Ct));
        db.ChangeTracker.Clear();
        await FirstAdministrator.ResetPasswordAsync(db, "first-admin", changed, Ct);

        await using var after = _database.Open();
        user = await after.Users.SingleAsync(u => u.UserName == "First-Admin", Ct);
        Assert.True(PasswordHasher.Verify(changed, user.PasswordHash));
        Assert.False(user.IsLocked(DateTimeOffset.UtcNow));
        Assert.False(await after.UserSessions.AnyAsync(Ct));
        Assert.True(await after.AuditEvents.AnyAsync(e => e.Action == "password_reset_on_server" && e.RecordId == user.Id, Ct));

        user.IsActive = false;
        await after.SaveChangesAsync(Ct);
        await Assert.ThrowsAsync<DomainException>(() => FirstAdministrator.ResetPasswordAsync(after, "First-Admin", changed, Ct));
    }
}
