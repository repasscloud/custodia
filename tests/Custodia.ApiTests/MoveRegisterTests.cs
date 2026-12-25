using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Custodia.Contracts;
using Custodia.Domain.CustomFields;
using Custodia.Domain.Organisation;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>Moving a standalone register to a server.</summary>
public sealed class MoveRegisterTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!;
    private readonly string _p = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
    public async ValueTask InitializeAsync() => _admin = await api.As("System Administrator");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static readonly Guid Unused = Guid.NewGuid();

    /// <summary>A desk, and inside it a laptop that Sam holds. The desk is listed last, although it must be saved first.</summary>
    private RegisterMove Register(bool required = false)
    {
        MovedNode site = new(Guid.NewGuid(), $"{_p} Site", Kind: "Site"), room = new(Guid.NewGuid(), "Room 1", site.Id, Kind: "Room"), team = new(Guid.NewGuid(), $"{_p} Team"),
            category = new(Guid.NewGuid(), $"{_p} Things"), shop = new(Guid.NewGuid(), $"{_p} Shop"), status = new(Guid.NewGuid(), "available", Kind: "Available");
        var sam = new MovedPerson(Guid.NewGuid(), $"{_p} Sam", $"{_p}@example.com", $"{_p}-7", team.Id);
        var ram = new MovedField(Guid.NewGuid(), $"{_p} RAM", "Integer", category.Id, IsRequired: required);
        var desk = new MovedAsset(Guid.NewGuid(), new($"{_p}-1", "Desk", category.Id, status.Id, LocationId: room.Id));
        var laptop = new MovedAsset(Guid.NewGuid(), new($"{_p}-2", "Laptop", category.Id, status.Id, "Fair", "Dell", "X1", "SN1", "About", "Notes", room.Id, team.Id, sam.Id, desk.Id,
            new(2026, 1, 2), 12.5m, "AUD", shop.Id, new(2027, 1, 2), new Dictionary<Guid, string?> { [ram.Id] = "16" }));
        return new([room, site], [team], [category, new(Unused, $"{_p} Never used")], [shop], [status], [sam], [ram], [laptop, desk]);
    }

    private static RegisterMove With(RegisterMove r, params MovedAsset[] assets) => r with { Assets = assets };

    private Task<HttpResponseMessage> Send(RegisterMove register, bool check = false, HttpClient? client = null) =>
        (client ?? _admin).PostAsJsonAsync($"/api/imports/register{(check ? "?check=true" : "")}", register, Ct);

    private async Task<RegisterMoveResult> Move(RegisterMove register, bool check = false)
    {
        var response = await Send(register, check);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RegisterMoveResult>(Ct))!;
    }

    private async Task<AssetDetail> Get(Guid id) => (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{id}", Ct))!;

    [Fact]
    public async Task A_check_changes_nothing_and_the_move_brings_everything_with_the_same_ids()
    {
        var register = Register(required: true);
        var (laptop, desk) = (register.Assets![0], register.Assets[1]);
        var check = await Move(register, check: true);
        Assert.Equal((2, 0, 0, null), (check.Moved, check.AlreadyHere, check.Problems.Count, check.ImportId));
        Assert.Contains($"Location: {_p} Site > Room 1", check.WillCreate);
        Assert.DoesNotContain(check.WillCreate, w => w.Contains("Never used") || w.StartsWith("Status:"));
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync($"/api/assets/{laptop.Id}", Ct)).StatusCode);
        await using (var db = api.Database.Open()) Assert.False(await db.Locations.AnyAsync(l => l.Name == $"{_p} Site", Ct));

        var done = await Move(register);
        Assert.Equal(2, done.Moved);
        Assert.Equal(check.WillCreate, done.WillCreate);
        var moved = await Get(laptop.Id);
        Assert.Equal((desk.Id, "Room 1", $"{_p} Team", $"{_p} Sam", $"{_p} Shop", "Fair", "Available"),
            (moved.ParentId, moved.Summary.Location, moved.Summary.Department, moved.Summary.Custodian, moved.Supplier, moved.Summary.Condition, moved.Summary.Status));
        Assert.Equal((12.5m, "AUD", new DateOnly(2027, 1, 2), "16"), (moved.PurchasePrice, moved.Currency, moved.Summary.WarrantyExpiry, moved.Fields.Single().Value));
        await using (var db = api.Database.Open())
        {
            var sam = await db.People.SingleAsync(p => p.Name == $"{_p} Sam", Ct);
            Assert.Equal(($"{_p}@example.com", $"{_p}-7"), (sam.Email, sam.ExternalId));
            Assert.Equal(LocationKind.Room, (await db.Locations.SingleAsync(l => l.Id == register.Locations![0].Id, Ct)).Kind);
            // The desk has no value, so the field became required only afterwards.
            Assert.True((await db.CustomFields.SingleAsync(f => f.Name == $"{_p} RAM", Ct)).IsRequired);
        }
        // From then on the server's rule applies, as it does to an import.
        var late = desk with { Id = Guid.NewGuid(), Asset = desk.Asset with { Tag = $"{_p}-3" } };
        Assert.Contains("RAM is required", (await Move(With(register, late), check: true)).Problems.Single().Message);
    }

    [Fact]
    public async Task Moving_again_brings_only_what_is_new()
    {
        var register = Register();
        await Move(register);
        var again = await Move(register);
        Assert.Equal((0, 2, 0, 0, null), (again.Moved, again.AlreadyHere, again.Problems.Count, again.WillCreate.Count, again.ImportId));
        var more = register.Assets![1] with { Id = Guid.NewGuid(), Asset = register.Assets[1].Asset with { Tag = $"{_p}-3" } };
        var third = await Move(With(register, [.. register.Assets, more]));
        Assert.Equal((1, 2), (third.Moved, third.AlreadyHere));
    }

    [Fact]
    public async Task Clashes_are_reported_and_stop_the_move_unless_left_out()
    {
        var first = Register();
        await Move(first);
        var second = Register();
        var clash = second.Assets![1] with { Asset = second.Assets[1].Asset with { Tag = $"{_p}-1".ToLowerInvariant() } };
        var fine = second.Assets[1] with { Id = Guid.NewGuid(), Asset = second.Assets[1].Asset with { Tag = $"{_p}-9" } };
        var inside = second.Assets[0] with { Asset = second.Assets[0].Asset with { Tag = $"{_p}-8" } };
        var register = With(second, clash, fine, inside);
        var check = await Move(register, check: true);
        Assert.Equal((1, 2), (check.Moved, check.Problems.Count));
        Assert.Contains("already has this tag", check.Problems.Single(p => p.Id == clash.Id).Message);
        Assert.Contains("parent asset", check.Problems.Single(p => p.Id == inside.Id).Message);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(register)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync($"/api/assets/{fine.Id}", Ct)).StatusCode);
        Assert.Equal(1, (await Move(register with { LeaveOutProblems = true })).Moved);
        Assert.Equal("Desk", (await Get(fine.Id)).Summary.Name);
    }

    [Fact]
    public async Task What_is_already_here_is_used_and_different_people_or_fields_are_not_merged()
    {
        var one = Register();
        await Move(one);
        // The same register typed again on another computer: everything has other IDs.
        var two = Register();
        var other = new MovedPerson(Guid.NewGuid(), one.People![0].Name, $"other-{_p}@example.com");
        var text = two.Fields![0] with { Id = Guid.NewGuid(), Type = "Text", IsActive = false };
        var asset = two.Assets![1] with { Asset = two.Assets[1].Asset with { Tag = $"{_p}-5", CustodianId = other.Id, Fields = new Dictionary<Guid, string?> { [text.Id] = "plenty", [two.Fields[0].Id] = "8" } } };
        var result = await Move(With(two with { People = [two.People![0], other], Fields = [two.Fields[0], text] }, asset));
        Assert.Equal([$"Person: {other.Name}", $"Custom field: {_p} RAM (moved)"], result.WillCreate);
        await using var db = api.Database.Open();
        Assert.Equal(other.Id, (await db.Assets.SingleAsync(a => a.Id == asset.Id, Ct)).CustodianId);
        var values = await db.CustomFieldValues.Where(v => v.AssetId == asset.Id).ToDictionaryAsync(v => v.FieldId, v => v.Display, Ct);
        Assert.Equal("8", values[one.Fields![0].Id]);
        Assert.Equal("plenty", values[text.Id]); // kept, although nobody uses the field any more
        Assert.False((await db.CustomFields.SingleAsync(f => f.Id == text.Id, Ct)).IsActive);
    }

    [Fact]
    public async Task Two_fields_with_one_name_on_one_asset_both_keep_their_values()
    {
        var register = Register();
        var (desk, ram) = (register.Assets![1], register.Fields![0]);
        var everywhere = ram with { Id = Guid.NewGuid(), CategoryId = null };
        var both = desk with { Asset = desk.Asset with { Fields = new Dictionary<Guid, string?> { [ram.Id] = "8", [everywhere.Id] = "64" } } };
        // The first time both are new. The second time another computer's register finds them here.
        await Move(With(register, both) with { Fields = [ram, everywhere] });
        var (ram2, everywhere2, again) = (ram with { Id = Guid.NewGuid() }, everywhere with { Id = Guid.NewGuid() }, Guid.NewGuid());
        var second = both with { Id = again, Asset = both.Asset with { Tag = $"{_p}-4", Fields = new Dictionary<Guid, string?> { [ram2.Id] = "8", [everywhere2.Id] = "64" } } };
        var result = await Move(With(register, second) with { Fields = [ram2, everywhere2] });
        Assert.True(result.WillCreate.Count <= 1, string.Join(", ", result.WillCreate));
        await using var db = api.Database.Open();
        foreach (var id in new[] { both.Id, again })
            Assert.Equal(["64", "8"], (await db.CustomFieldValues.Where(v => v.AssetId == id).Select(v => v.Display).ToListAsync(Ct)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Values_from_an_earlier_category_move_too()
    {
        var register = Register();
        var (desk, ram) = (register.Assets![1], register.Fields![0]);
        var earlier = new MovedNode(Guid.NewGuid(), $"{_p} Earlier");
        var changed = desk with { Asset = desk.Asset with { Fields = new Dictionary<Guid, string?> { [ram.Id] = "8" } } };
        var result = await Move(With(register, changed) with { Categories = [.. register.Categories!, earlier], Fields = [ram with { CategoryId = earlier.Id }] });
        Assert.Empty(result.Problems);
        await using var db = api.Database.Open();
        Assert.Equal("8", (await db.CustomFieldValues.SingleAsync(v => v.AssetId == changed.Id, Ct)).Display);

        // Typing in a field that does not apply is still refused.
        var typed = changed.Asset with { Tag = $"{_p}-5", CategoryId = (await db.Assets.SingleAsync(a => a.Id == changed.Id, Ct)).CategoryId, StatusId = (await db.AssetStatuses.FirstAsync(Ct)).Id, LocationId = null, DepartmentId = null, CustodianId = null, SupplierId = null, ParentId = null };
        Assert.Contains("does not apply to this category", await (await _admin.PostAsJsonAsync("/api/assets", typed, Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Dropdown_choices_that_were_removed_later_move_too()
    {
        var register = Register();
        var desk = register.Assets![1];
        var one = new MovedField(Guid.NewGuid(), $"{_p} Grade", "Select", Options: ["A", "B"]);
        var many = one with { Id = Guid.NewGuid(), Name = $"{_p} Extras", Type = "MultiSelect" };
        var old = desk with { Asset = desk.Asset with { Fields = new Dictionary<Guid, string?> { [one.Id] = "Old", [many.Id] = "Gone; B" } } };
        Assert.Empty((await Move(With(register, old) with { Fields = [one, many] })).Problems);
        await using var db = api.Database.Open();
        Assert.Equal(["B; Gone", "Old"], (await db.CustomFieldValues.Where(v => v.AssetId == old.Id).Select(v => v.Display).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        Assert.Equal(["A", "B"], (await db.CustomFields.SingleAsync(f => f.Id == one.Id, Ct)).Options); // the choice itself does not come back
    }

    [Fact]
    public async Task Dropdown_choices_that_differ_only_by_case_become_one()
    {
        var register = Register();
        var field = new MovedField(Guid.NewGuid(), $"{_p} Colour", "Select", Options: ["Red", "red", "Blue"]);
        var desk = register.Assets![1];
        desk = desk with { Asset = desk.Asset with { Fields = new Dictionary<Guid, string?> { [field.Id] = "red" } } };
        Assert.Empty((await Move(With(register, desk) with { Fields = [field] })).Problems);
        await using var db = api.Database.Open();
        Assert.Equal(["Red", "Blue"], (await db.CustomFields.SingleAsync(f => f.Id == field.Id, Ct)).Options);
        Assert.Equal("Red", (await db.CustomFieldValues.SingleAsync(v => v.AssetId == desk.Id, Ct)).Display);
    }

    [Fact]
    public async Task A_field_that_allows_repeats_does_not_use_one_here_that_does_not()
    {
        var one = Register();
        await Move(one with { Fields = [one.Fields![0] with { IsUnique = true }] });
        var two = Register();
        var values = new Dictionary<Guid, string?> { [two.Fields![0].Id] = "8" };
        var desk = two.Assets![1] with { Asset = two.Assets[1].Asset with { Tag = $"{_p}-5", Fields = values } };
        var result = await Move(With(two, desk, desk with { Id = Guid.NewGuid(), Asset = desk.Asset with { Tag = $"{_p}-6" } }));
        Assert.Equal((2, 0), (result.Moved, result.Problems.Count));
        Assert.Equal([$"Custom field: {_p} RAM (moved)"], result.WillCreate);
    }

    [Fact]
    public async Task An_asset_left_out_before_can_follow_with_a_value_in_a_field_no_longer_used()
    {
        var register = Register();
        var old = register.Fields![0] with { IsActive = false };
        var desk = register.Assets![1] with { Asset = register.Assets[1].Asset with { Fields = new Dictionary<Guid, string?> { [old.Id] = "8" } } };
        var clash = desk with { Id = Guid.NewGuid() };
        Assert.Equal(1, (await Move(With(register, desk, clash) with { Fields = [old], LeaveOutProblems = true })).Moved);
        var result = await Move(With(register, desk, clash with { Asset = clash.Asset with { Tag = $"{_p}-7" } }) with { Fields = [old] });
        Assert.Equal((1, 1, 0), (result.Moved, result.AlreadyHere, result.Problems.Count));
        await using var db = api.Database.Open();
        Assert.Equal("8", (await db.CustomFieldValues.SingleAsync(v => v.AssetId == clash.Id, Ct)).Display);
        Assert.False((await db.CustomFields.SingleAsync(f => f.Id == old.Id, Ct)).IsActive);
    }

    [Fact]
    public async Task A_reference_moves_as_text_because_standalone_accepts_anything_there()
    {
        var register = Register();
        var order = new MovedField(Guid.NewGuid(), $"{_p} Order", "Reference");
        var desk = register.Assets![1] with { Asset = register.Assets[1].Asset with { Fields = new Dictionary<Guid, string?> { [order.Id] = "PO-123" } } };
        Assert.Empty((await Move(With(register, desk) with { Fields = [order] })).Problems);
        await using var db = api.Database.Open();
        Assert.Equal("PO-123", (await db.CustomFieldValues.SingleAsync(v => v.AssetId == desk.Id, Ct)).Display);
        Assert.Equal(CustomFieldType.Text, (await db.CustomFields.SingleAsync(f => f.Id == order.Id, Ct)).Type);
    }

    [Fact]
    public async Task Names_that_are_too_long_here_are_shortened_and_stay_apart()
    {
        var register = Register();
        // The emoji is two characters, and the cut falls between them.
        var name = $"{_p} ".PadRight(95, 'x') + string.Concat(Enumerable.Repeat("\U0001F4BB", 20));
        MovedField a = new(Guid.NewGuid(), name + "a", "Text"), b = a with { Id = Guid.NewGuid(), Name = name + "b" };
        MovedNode c = new(Guid.NewGuid(), name + "c", Kind: "Available"), d = c with { Id = Guid.NewGuid(), Name = name + "d" };
        var desk = register.Assets![1];
        desk = desk with { Asset = desk.Asset with { StatusId = c.Id, Fields = new Dictionary<Guid, string?> { [a.Id] = "1", [b.Id] = "2" } } };
        var other = desk with { Id = Guid.NewGuid(), Asset = desk.Asset with { Tag = $"{_p}-8", StatusId = d.Id } };
        register = With(register, desk, other) with { Fields = [a, b], Statuses = [c, d] };
        Assert.Equal((2, 0), ((await Move(register)).Moved, (await Move(register)).WillCreate.Count));
        await using var db = api.Database.Open();
        Assert.Equal(["1", "2"], (await db.CustomFieldValues.Where(v => v.AssetId == desk.Id).Select(v => v.Display).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        var fields = await db.CustomFields.Where(f => f.Id == a.Id || f.Id == b.Id).Select(f => f.Name).ToListAsync(Ct);
        var statuses = await db.AssetStatuses.Where(s => s.Id == c.Id || s.Id == d.Id).Select(s => s.Name).ToListAsync(Ct);
        Assert.Equal((2, 2), (fields.Distinct().Count(), statuses.Distinct().Count()));
        Assert.All(fields.Concat(statuses), n => Assert.True(n.StartsWith(_p) && n.Length <= 100 && !n.Contains('\uFFFD')));
    }

    [Fact]
    public async Task A_move_is_undone_like_an_import_and_photos_can_follow_it()
    {
        var register = Register();
        var laptop = register.Assets![0];
        var done = await Move(With(register, laptop with { IsArchived = true, Asset = laptop.Asset with { ParentId = null } }, register.Assets[1]));
        Assert.True((await Get(laptop.Id)).Summary.IsArchived);

        var upload = Guid.NewGuid();
        for (var i = 0; i < 2; i++) // sent again, as after a lost connection
        {
            var pdf = new ByteArrayContent("%PDF-1.4\n%%EOF"u8.ToArray()) { Headers = { ContentType = new MediaTypeHeaderValue("application/pdf") } };
            var form = new MultipartFormDataContent { { pdf, "file", "manual.pdf" }, { new StringContent("Document"), "kind" }, { new StringContent($"{upload}"), "uploadId" } };
            var reply = await _admin.PostAsync($"/api/assets/{register.Assets[1].Id}/attachments", form, Ct);
            Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync(Ct));
        }
        Assert.Single((await _admin.GetFromJsonAsync<List<AttachmentDto>>($"/api/assets/{register.Assets[1].Id}/attachments", Ct))!);

        Assert.Contains((await _admin.GetFromJsonAsync<List<ImportJobDto>>("/api/imports", Ct))!, j => j.Id == done.ImportId && j is { FileName: "Standalone register", Created: 2 });
        var undone = await _admin.PostAsync($"/api/imports/{done.ImportId}/undo", null, Ct);
        var counts = (await undone.Content.ReadFromJsonAsync<ImportUndoResult>(Ct))!;
        Assert.Equal((2, 0), (counts.Archived, counts.Skipped));
        Assert.True((await Get(register.Assets[1].Id)).Summary.IsArchived);
        Assert.Contains("archived now", (await Move(register, check: true)).Problems.Single(p => p.Id == register.Assets[1].Id).Message);
    }

    [Fact]
    public async Task It_needs_the_right_permissions_and_a_sound_register()
    {
        var register = Register();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(register, client: await api.As("Asset Manager"))).StatusCode); // may import, but not add places
        Guid department;
        await using (var db = api.Database.Open())
        {
            var made = new Department(api.Database.OrganisationId, $"{_p} Limited");
            db.Add(made);
            await db.SaveChangesAsync(Ct);
            department = made.Id;
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(register, client: await api.As("Asset Administrator", department))).StatusCode);

        var (desk, laptop) = (register.Assets![1], register.Assets[0]);
        async Task Refused(RegisterMove bad) => Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(bad)).StatusCode);
        await Refused(With(register, laptop, desk with { Asset = desk.Asset with { ParentId = laptop.Id } }));
        await Refused(With(register, desk, desk));
        await Refused(With(register, desk with { Asset = null! }));
        await Refused(With(register, desk with { Id = Guid.Empty }));
        await Refused(With(register, desk with { Asset = desk.Asset with { LocationId = Guid.NewGuid() } }));
        await Refused(register with { Locations = [register.Locations![0]] }); // its parent is missing
        await using (var db = api.Database.Open()) Assert.False(await db.Assets.AnyAsync(a => a.Tag.StartsWith(_p), Ct));
    }
}
