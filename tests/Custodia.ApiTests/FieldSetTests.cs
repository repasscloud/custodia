using System.Net;
using System.Net.Http.Json;
using Custodia.Contracts;
using Custodia.Infrastructure.Structure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class FieldSetTests(DatabaseServer server) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    // Each test needs an empty register, so each has its own server.
    private readonly ApiFixture _api = new(server);
    private HttpClient _admin = null!;
    public async ValueTask InitializeAsync() { await _api.InitializeAsync(); _admin = await _api.As("Asset Administrator"); }
    public ValueTask DisposeAsync() => _api.DisposeAsync();

    private async Task<FieldSetDto> Set(string id) => (await _admin.GetFromJsonAsync<List<FieldSetDto>>("/api/field-sets", Ct))!.Single(s => s.Id == id);
    private async Task<FieldSetResult> Add(string id) =>
        (await (await _admin.PostAsync($"/api/field-sets/{id}", null, Ct)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<FieldSetResult>(Ct))!;
    private async Task<List<CustomFieldDto>> Fields() => (await _admin.GetFromJsonAsync<List<CustomFieldDto>>("/api/custom-fields", Ct))!;
    private async Task<List<NodeDto>> Categories() => (await _admin.GetFromJsonAsync<List<NodeDto>>("/api/categories", Ct))!;

    [Theory]
    [InlineData("office")]
    [InlineData("university")]
    [InlineData("construction")]
    public async Task Adding_a_set_does_what_the_list_said_and_a_second_time_nothing(string id)
    {
        var before = await Set(id);
        var result = await Add(id);
        Assert.Equal((before.Categories.Count(c => c.IsNew), before.Categories.Sum(c => c.Fields.Count(f => f.IsNew))), (result.Categories, result.Fields));
        Assert.Equal((result.Categories, result.Fields), ((await Categories()).Count, (await Fields()).Count));
        Assert.All(await Fields(), f => Assert.False(f.IsRequired)); // a required field would block edits of assets that already exist
        Assert.Equal(new FieldSetResult(0, 0), await Add(id));
        Assert.DoesNotContain((await Set(id)).Categories, c => c.IsNew || c.Fields.Any(f => f.IsNew));
    }

    [Fact]
    public async Task What_is_already_there_is_kept_as_it_is()
    {
        async Task<T> Post<T>(string path, object body) => (await (await _admin.PostAsJsonAsync(path, body, Ct)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<T>(Ct))!;
        var fleet = await Post<NodeDto>("/api/categories", new NodeInput("Fleet"));
        var vehicle = await Post<NodeDto>("/api/categories", new NodeInput("VEHICLES", fleet.Id));
        var plate = await Post<CustomFieldDto>("/api/custom-fields", new CustomFieldInput("registration", "Select", vehicle.Id, ["A", "B"]));
        var shared = await Post<CustomFieldDto>("/api/custom-fields", new CustomFieldInput("Engine hours", "Text"));

        await Add("construction");

        Assert.Equal(vehicle, Assert.Single(await Categories(), c => c.Name.Equals("Vehicles", StringComparison.OrdinalIgnoreCase)));
        var fields = await Fields();
        Assert.Equivalent(plate, Assert.Single(fields, f => f.Name.Equals("Registration", StringComparison.OrdinalIgnoreCase) && f.CategoryId == vehicle.Id));
        Assert.Equivalent(shared, Assert.Single(fields, f => f.Name == "Engine hours")); // it already covers every category
        Assert.Contains(fields, f => f.CategoryId == vehicle.Id && f.Name == "Registration expiry");
    }

    [Theory]
    [InlineData("Plant", "Safety gear")]
    [InlineData("Safety gear", "Plant")]
    public async Task No_asset_gets_two_fields_with_the_same_name(string parent, string child)
    {
        async Task<Guid> Category(string name, Guid? inside = null) =>
            (await (await _admin.PostAsJsonAsync("/api/categories", new NodeInput(name, inside), Ct)).Content.ReadFromJsonAsync<NodeDto>(Ct))!.Id;
        var top = await Category(parent);
        await Category(child, top);
        // This one is already on a subcategory, so adding it to Power tools would give drills two of them.
        var drills = await Category("Drills", await Category("Power tools"));
        await _admin.PostAsJsonAsync("/api/custom-fields", new CustomFieldInput("Voltage", "Text", drills), Ct);

        await Add("construction");

        var parents = (await Categories()).ToDictionary(c => c.Id, c => c.ParentId);
        var fields = await Fields();
        foreach (var id in parents.Keys)
        {
            var above = new HashSet<Guid?> { null };
            for (Guid? c = id; c is { } at; c = parents[at]) above.Add(at);
            Assert.Distinct(fields.Where(f => above.Contains(f.CategoryId)).Select(f => f.Name));
        }
    }

    [Fact]
    public async Task Sets_can_be_combined_and_added_by_two_people_at_once()
    {
        await Task.WhenAll(Add("office"), Add("office"), Add("university"));
        var categories = await Categories();
        Assert.Equal(categories.Count, categories.DistinctBy(c => (c.Name, c.ParentId)).Count());
        var fields = await Fields();
        Assert.Equal(fields.Count, fields.DistinctBy(f => (f.Name, f.CategoryId)).Count());
    }

    [Fact]
    public async Task Only_people_who_manage_fields_can_add_a_set()
    {
        var manager = await _api.As("Asset Manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsync("/api/field-sets/office", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PostAsync("/api/field-sets/castle", null, Ct)).StatusCode);
        Assert.Empty(await Fields());
    }

    [Fact]
    public async Task Every_change_is_in_the_history()
    {
        var result = await Add("office");
        await using var db = _api.Database.Open();
        Assert.Equal(result.Fields, await db.AuditEvents.CountAsync(e => e.RecordType == "CustomFieldDefinition" && e.Action == "created" && e.ActorName != "System", Ct));
    }

    [Fact]
    public void Names_in_a_set_are_not_repeated() => Assert.All(FieldSets.All, s =>
    {
        Assert.Distinct(s.Categories.Select(c => c.Name));
        Assert.All(s.Categories, c => Assert.Distinct(c.Fields.Select(f => f.Name)));
    });
}
