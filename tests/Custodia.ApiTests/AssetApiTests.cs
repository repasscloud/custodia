using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Custodia.Contracts;
using Xunit;

namespace Custodia.ApiTests;

public sealed class AssetApiTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!;
    private Dictionary<string, Guid> _status = null!;
    private Guid _laptops;

    public async ValueTask InitializeAsync()
    {
        _admin = await api.As("System Administrator");
        _status = (await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses"))!.ToDictionary(s => s.Name, s => s.Id);
        _laptops = await Node("categories", Unique("Laptop"));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, 40)];

    private async Task<T> Post<T>(string url, object body, HttpClient? client = null)
    {
        var response = await (client ?? _admin).PostAsJsonAsync(url, body, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task<Guid> Node(string route, string name, Guid? parent = null) =>
        (await Post<NodeDto>($"/api/{route}", new NodeInput(name, parent))).Id;

    private AssetInput Input(string? tag = null) => new(tag ?? Unique("LT"), "Laptop", _laptops, _status["Available"]);
    private Task<RecordVersion> Create(AssetInput input, HttpClient? client = null) => Post<RecordVersion>("/api/assets", input, client);
    private async Task<AssetDetail> Get(Guid id) => (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{id}", Ct))!;

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, int version, object? body = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request, Ct);
    }

    private static async Task AssertError(HttpResponseMessage response, int status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == (int)response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private async Task<Page<AssetSummary>> Search(string query, HttpClient? client = null) =>
        (await (client ?? _admin).GetFromJsonAsync<Page<AssetSummary>>($"/api/assets?{query}", Ct))!;

    [Fact]
    public async Task Asset_round_trips_every_field()
    {
        var location = await Node("locations", "Room");
        var department = await Node("departments", "IT");
        var supplier = await Node("suppliers", "Supplier");
        var person = await Post<PersonDto>("/api/people", new PersonInput("Sam"));
        var parent = await Create(Input());
        var input = Input() with
        {
            Condition = "New", Manufacturer = "Dell", Model = "XPS", SerialNumber = "S1", Description = "D", Notes = "N",
            LocationId = location, DepartmentId = department, CustodianId = person.Id, ParentId = parent.Id,
            PurchaseDate = new DateOnly(2026, 1, 2), PurchasePrice = 1999.95m, Currency = "AUD", SupplierId = supplier,
            WarrantyExpiry = new DateOnly(2029, 1, 2),
        };
        var saved = await Get((await Create(input)).Id);
        Assert.Equal(("Dell", "XPS", "S1", "New"), (saved.Summary.Manufacturer, saved.Summary.Model, saved.Summary.SerialNumber, saved.Summary.Condition));
        Assert.Equal(("Room", "IT", "Sam", "Supplier"), (saved.Summary.Location, saved.Summary.Department, saved.Summary.Custodian, saved.Supplier));
        Assert.Equal((1999.95m, "AUD", "D", "N"), (saved.PurchasePrice, saved.Currency, saved.Description, saved.Notes));
        Assert.Equal(input.WarrantyExpiry, saved.Summary.WarrantyExpiry);
        Assert.Equal(saved.Summary.Id, Assert.Single((await Get(parent.Id)).Children).Id);
    }

    [Fact]
    public async Task Twenty_people_changing_one_asset_at_once_never_overwrite_each_other()
    {
        var input = Input();
        var asset = await Create(input);
        var people = new List<HttpClient>();
        for (var i = 0; i < 20; i++) people.Add(await api.As("Asset Manager"));
        // Everyone has read version 1.
        var saves = await Task.WhenAll(people.Select((p, i) => Send(p, HttpMethod.Put, $"/api/assets/{asset.Id}", 1, input with { Name = $"Name {i}" })));
        var winner = Array.FindIndex(saves, r => r.IsSuccessStatusCode);
        Assert.Equal(1, saves.Count(r => r.IsSuccessStatusCode));
        foreach (var lost in saves.Where(r => !r.IsSuccessStatusCode)) await AssertError(lost, 409, "conflict");
        Assert.Equal(($"Name {winner}", 2), ((await Get(asset.Id)).Summary.Name, (await Get(asset.Id)).Summary.Version));

        // Those who read it again and retry all get through, one after another.
        await Task.WhenAll(people.Select(async (p, i) =>
        {
            HttpResponseMessage reply;
            do
            {
                var now = (await p.GetFromJsonAsync<AssetDetail>($"/api/assets/{asset.Id}", Ct))!.Summary.Version;
                reply = await Send(p, HttpMethod.Put, $"/api/assets/{asset.Id}", now, input with { Name = $"Again {i}" });
            } while (reply.StatusCode == HttpStatusCode.Conflict);
            Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync(Ct));
        }));
        Assert.Equal(22, (await Get(asset.Id)).Summary.Version);
        await using var db = api.Database.Open();
        Assert.Equal(21, db.AuditEvents.Count(e => e.RecordId == asset.Id && e.Action == "updated"));
    }

    [Fact]
    public async Task One_tag_added_by_many_people_at_once_is_saved_once()
    {
        var input = Input();
        var adds = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => _admin.PostAsJsonAsync("/api/assets", input, Ct)));
        Assert.Equal(1, adds.Count(r => r.IsSuccessStatusCode));
        foreach (var lost in adds.Where(r => !r.IsSuccessStatusCode)) await AssertError(lost, 409, "duplicate");
    }

    [Fact]
    public async Task Duplicate_tag_is_a_clear_conflict()
    {
        var input = Input();
        await Create(input);
        await AssertError(await _admin.PostAsJsonAsync("/api/assets", input with { Tag = input.Tag.ToLowerInvariant() }, Ct), 409, "duplicate");
    }

    [Fact]
    public async Task Stale_update_is_refused_and_keeps_the_first_change()
    {
        var input = Input();
        var asset = await Create(input);
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, HttpMethod.Put, $"/api/assets/{asset.Id}", 1, input with { Name = "First" })).StatusCode);
        await AssertError(await Send(_admin, HttpMethod.Put, $"/api/assets/{asset.Id}", 1, input with { Name = "Second" }), 409, "conflict");
        Assert.Equal("First", (await Get(asset.Id)).Summary.Name);
    }

    [Fact]
    public async Task Parent_loops_are_refused()
    {
        var top = Input();
        var a = await Create(top);
        var b = await Create(Input() with { ParentId = a.Id });
        await AssertError(await Send(_admin, HttpMethod.Put, $"/api/assets/{a.Id}", 1, top with { ParentId = b.Id }), 422, "invalid");
        var site = await Node("locations", "Site");
        var room = await Node("locations", "Room", site);
        await AssertError(await Send(_admin, HttpMethod.Put, $"/api/locations/{site}", 1, new NodeInput("Site", room)), 422, "invalid");
    }

    [Fact]
    public async Task Filtering_by_a_place_includes_everything_inside_it()
    {
        var site = await Node("locations", "Adelaide");
        var floor = await Node("locations", "Level 1", await Node("locations", "Head Office", site));
        var other = await Node("locations", "Sydney");
        var inside = await Create(Input() with { LocationId = floor });
        await Create(Input() with { LocationId = other });
        Assert.Equal(inside.Id, Assert.Single((await Search($"locationId={site}")).Items).Id);
    }

    [Fact]
    public async Task Search_ignores_case_and_needs_every_word()
    {
        var word = Unique("zeb");
        var match = await Create(Input() with { Name = $"{word} Notebook", Manufacturer = "Lenovo" });
        await Create(Input() with { Name = $"{word} Printer", Manufacturer = "Brother" });
        Assert.Equal(2, (await Search($"search={word.ToUpperInvariant()}")).Total);
        Assert.Equal(match.Id, Assert.Single((await Search($"search=LENOVO {word}")).Items).Id);
        Assert.Equal(0, (await Search("search=100%25_nothing")).Total);
    }

    [Fact]
    public async Task Pages_do_not_repeat_or_lose_assets()
    {
        var category = await Node("categories", "Paged");
        for (var i = 0; i < 7; i++) await Create(Input() with { CategoryId = category });
        var seen = new List<Guid>();
        for (var page = 1; page <= 3; page++)
            seen.AddRange((await Search($"categoryId={category}&sort=name&pageSize=3&page={page}")).Items.Select(a => a.Id));
        Assert.Equal(7, seen.Distinct().Count());
        Assert.Equal(7, seen.Count);
    }

    [Fact]
    public async Task Custom_fields_apply_to_subcategories_and_are_validated()
    {
        var vehicles = await Node("categories", "Vehicle");
        var vans = await Node("categories", "Van", vehicles);
        var odometer = await Post<CustomFieldDto>("/api/custom-fields", new CustomFieldInput("Odometer", "Integer", vehicles, IsRequired: true));
        var fuel = await Post<CustomFieldDto>("/api/custom-fields", new CustomFieldInput("Fuel", "Select", vehicles, ["Petrol", "Diesel"]));
        var van = Input() with { CategoryId = vans };

        await AssertError(await _admin.PostAsJsonAsync("/api/assets", van, Ct), 422, "invalid");
        await AssertError(await _admin.PostAsJsonAsync("/api/assets", van with { Fields = new Dictionary<Guid, string?> { [odometer.Id] = "far" } }, Ct), 422, "invalid");
        await AssertError(await _admin.PostAsJsonAsync("/api/assets", Input() with { Fields = new Dictionary<Guid, string?> { [odometer.Id] = "1" } }, Ct), 422, "invalid");

        var asset = await Create(van with { Fields = new Dictionary<Guid, string?> { [odometer.Id] = "1200", [fuel.Id] = "diesel" } });
        Assert.Equal(["1200", "Diesel"], (await Get(asset.Id)).Fields.OrderBy(f => f.Value).Select(f => f.Value));
        Assert.Equal(asset.Id, Assert.Single((await Search($"field.{fuel.Id}=DIESEL")).Items).Id);
        Assert.Equal(0, (await Search($"field.{fuel.Id}=Petrol")).Total);
    }

    [Fact]
    public async Task Assign_and_return_update_status_and_history()
    {
        var person = await Post<PersonDto>("/api/people", new PersonInput("Alex"));
        var asset = await Create(Input());
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, HttpMethod.Post, $"/api/assets/{asset.Id}/assign", 1, new AssignRequest(person.Id, "New starter"))).StatusCode);
        var assigned = await Get(asset.Id);
        Assert.Equal(("Assigned", "Alex"), (assigned.Summary.Status, assigned.Summary.Custodian));
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, HttpMethod.Post, $"/api/assets/{asset.Id}/return", 2, new ReturnRequest(null, null))).StatusCode);
        var returned = await Get(asset.Id);
        Assert.Equal(("Available", null), (returned.Summary.Status, returned.Summary.Custodian));
        var history = await _admin.GetFromJsonAsync<List<HistoryEntry>>($"/api/assets/{asset.Id}/history", Ct);
        Assert.Equal(["updated", "updated", "created"], history!.Select(h => h.Action));
    }

    [Fact]
    public async Task Stolen_asset_cannot_be_assigned()
    {
        var person = await Post<PersonDto>("/api/people", new PersonInput("Kim"));
        var asset = await Create(Input() with { StatusId = _status["Stolen"] });
        await AssertError(await Send(_admin, HttpMethod.Post, $"/api/assets/{asset.Id}/assign", 1, new AssignRequest(person.Id, null)), 422, "invalid");
    }

    [Fact]
    public async Task Department_manager_only_sees_and_changes_their_departments()
    {
        var mine = await Node("departments", "Mine");
        var below = await Node("departments", "Below", mine);
        var theirs = await Node("departments", "Theirs");
        var visible = await Create(Input() with { DepartmentId = below });
        var hidden = await Create(Input() with { DepartmentId = theirs });
        var unassigned = await Create(Input());
        var manager = await api.As("Department Manager", mine);

        Assert.Equal(visible.Id, Assert.Single((await Search("", manager)).Items).Id);
        foreach (var id in new[] { hidden.Id, unassigned.Id })
            await AssertError(await manager.GetAsync($"/api/assets/{id}", Ct), 404, "not_found");
        await AssertError(await manager.GetAsync($"/api/assets/{hidden.Id}/history", Ct), 404, "not_found");
        await AssertError(await Send(manager, HttpMethod.Put, $"/api/assets/{hidden.Id}", 1, Input()), 404, "not_found");
        // They cannot push an asset out of their own area either.
        await AssertError(await Send(manager, HttpMethod.Put, $"/api/assets/{visible.Id}", 1, Input() with { DepartmentId = theirs }), 422, "invalid");
        await AssertError(await manager.PostAsJsonAsync("/api/assets/bulk",
            new BulkEditRequest([new(visible.Id, 1), new(hidden.Id, 1)], StatusId: _status["Sold"]), Ct), 404, "not_found");
    }

    [Fact]
    public async Task Read_only_user_cannot_change_anything()
    {
        var reader = await api.As("Read-only User");
        await AssertError(await reader.PostAsJsonAsync("/api/assets", Input(), Ct), 403, "forbidden");
        await AssertError(await reader.PostAsJsonAsync("/api/locations", new NodeInput("X"), Ct), 403, "forbidden");
        await AssertError(await reader.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput("X", "Text"), Ct), 403, "forbidden");
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/assets", Ct)).StatusCode);
    }

    [Fact]
    public async Task Bulk_edit_changes_all_or_nothing()
    {
        var a = await Create(Input());
        var b = await Create(Input());
        await AssertError(await _admin.PostAsJsonAsync("/api/assets/bulk",
            new BulkEditRequest([new(a.Id, 1), new(b.Id, 7)], StatusId: _status["Damaged"]), Ct), 409, "conflict");
        Assert.Equal("Available", (await Get(a.Id)).Summary.Status);
        var changed = await Post<List<RecordVersion>>("/api/assets/bulk", new BulkEditRequest([new(a.Id, 1), new(b.Id, 1)], StatusId: _status["Damaged"]));
        Assert.All(changed, c => Assert.Equal(2, c.Version));
        Assert.Equal("Damaged", (await Get(b.Id)).Summary.Status);
    }

    [Fact]
    public async Task Bulk_edit_cannot_be_used_to_bypass_archive_permission()
    {
        var asset = await Create(Input());
        var manager = await api.As("Asset Manager");
        await AssertError(await manager.PostAsJsonAsync("/api/assets/bulk", new BulkEditRequest([new(asset.Id, 1)], Archived: true), Ct), 403, "forbidden");
    }

    [Fact]
    public async Task Archived_assets_leave_the_register_but_keep_their_history()
    {
        var input = Input();
        var asset = await Create(input);
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, HttpMethod.Post, $"/api/assets/{asset.Id}/archive", 1)).StatusCode);
        Assert.Equal(0, (await Search($"search={input.Tag}")).Total);
        Assert.Equal(1, (await Search($"search={input.Tag}&archived=true")).Total);
        Assert.Equal(HttpStatusCode.OK, (await Send(_admin, HttpMethod.Post, $"/api/assets/{asset.Id}/restore", 2)).StatusCode);
        Assert.Equal(1, (await Search($"search={input.Tag}")).Total);
    }

    [Fact]
    public async Task Tag_lookup_ignores_case_and_records_in_use_cannot_be_deleted()
    {
        var input = Input();
        var asset = await Create(input);
        var found = await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/by-tag/{input.Tag.ToLowerInvariant()}", Ct);
        Assert.Equal(asset.Id, found!.Summary.Id);
        await AssertError(await Send(_admin, HttpMethod.Delete, $"/api/categories/{_laptops}", 1), 409, "in_use");
    }
}
