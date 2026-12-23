using System.Net;
using System.Net.Http.Json;
using Custodia.Contracts;
using Custodia.Infrastructure.Labels;
using Xunit;

namespace Custodia.ApiTests;

public sealed class StocktakeTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private HttpClient _admin = null!, _officer = null!;
    private Guid _category, _site, _room, _store;
    private Dictionary<string, Guid> _statuses = null!;

    public async ValueTask InitializeAsync()
    {
        (_admin, _officer) = (await api.As("System Administrator"), await api.As("Stocktake Officer"));
        _statuses = (await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.ToDictionary(s => s.Name, s => s.Id);
        _category = await Node("categories");
        _site = await Node("locations");
        _room = await Node("locations", _site);
        _store = await Node("locations", _site);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private async Task<Guid> Node(string route, Guid? parent = null) =>
        (await Read<NodeDto>(await _admin.PostAsJsonAsync($"/api/{route}", new NodeInput("N" + Guid.NewGuid().ToString("N")[..8], parent), Ct))).Id;

    private async Task<Guid> Asset(Guid? location, string status = "Available", string? serial = null, Guid? department = null) =>
        (await Read<RecordVersion>(await _admin.PostAsJsonAsync("/api/assets", new AssetInput("K" + Guid.NewGuid().ToString("N")[..10], "Item", _category, _statuses[status],
            SerialNumber: serial, LocationId: location, DepartmentId: department), Ct))).Id;

    private async Task<StocktakeDto> Start(Guid? location = null, HttpClient? client = null) =>
        await Read<StocktakeDto>(await (client ?? _officer).PostAsJsonAsync("/api/stocktakes", new StocktakeInput("Count " + Guid.NewGuid().ToString("N")[..6], location ?? _site), Ct));

    private async Task<CountResult> Count(StocktakeDto s, CountRequest request) => await Read<CountResult>(await _officer.PostAsJsonAsync($"/api/stocktakes/{s.Id}/counts", request, Ct));

    private static async Task<HttpResponseMessage> Do(HttpClient client, StocktakeDto s, string action, object? body = null, int? version = null)
    {
        var current = await client.GetFromJsonAsync<StocktakeDto>($"/api/stocktakes/{s.Id}", Ct);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/stocktakes/{s.Id}/{action}") { Content = JsonContent.Create(body ?? new { }) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version ?? current!.Version}\"");
        return await client.SendAsync(request, Ct);
    }

    private async Task<AssetSummary> Get(Guid id) => (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{id}", Ct))!.Summary;

    private async Task Edit(Guid id, Guid location)
    {
        var a = await Get(id);
        await Read<object>(await _admin.PostAsJsonAsync("/api/assets/bulk", new BulkEditRequest([new(id, a.Version)], LocationId: location), Ct));
    }

    [Fact]
    public async Task Full_count_updates_the_register_after_approval()
    {
        Guid ok = await Asset(_room), moved = await Asset(_room), missing = await Asset(_room), worn = await Asset(_store), left = await Asset(_room);
        Guid outside = await Node("locations"), stray = await Asset(outside), lost = await Asset(_room, "Missing");
        await Asset(_room, "Retired");
        var s = await Start();
        Assert.Equal(new StocktakeProgress(5, 0, 5, 0, 0, 0, 0, 0), s.Progress);

        Assert.Equal("Verified", (await Count(s, new(Code: LabelLinks.For(ok, null), LocationId: _room))).Item!.Outcome);
        Assert.Equal("WrongLocation", (await Count(s, new(AssetId: moved, LocationId: _store))).Item!.Outcome);
        Assert.Equal("Verified", (await Count(s, new(AssetId: worn, LocationId: _store, Condition: "Poor", Note: "Scratched"))).Item!.Outcome);
        Assert.Equal("Unexpected", (await Count(s, new(AssetId: stray, LocationId: _room))).Item!.Outcome);
        await Count(s, new(AssetId: lost, LocationId: _room));
        var last = await Count(s, new(Code: "MYSTERY-1", LocationId: _room));
        Assert.Equal(("Unknown", "MYSTERY-1"), (last.Item!.Outcome, last.Item.Code));
        Assert.Equal(new StocktakeProgress(5, 3, 2, 1, 1, 2, 1, 60), last.Progress);

        var found = await _officer.GetFromJsonAsync<Page<StocktakeItemDto>>($"/api/stocktakes/{s.Id}/items?show=discrepancies", Ct);
        Assert.Equal(7, found!.Total); // everything except the one that matched exactly
        var leftItem = found.Items.Single(i => i.AssetId == left).Id;

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Do(_admin, s, "complete", new CompleteStocktakeRequest())).StatusCode);
        await Read<StocktakeDto>(await Do(_officer, s, "review"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _officer.PostAsJsonAsync($"/api/stocktakes/{s.Id}/counts", new CountRequest(AssetId: missing), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Do(_officer, s, "complete", new CompleteStocktakeRequest())).StatusCode);
        Assert.Equal(_room, (await Get(moved)).LocationId); // nothing changes before approval
        var result = await Read<CompleteStocktakeResult>(await Do(_admin, s, "complete", new CompleteStocktakeRequest(LeaveAlone: [leftItem])));

        Assert.Equal(new CompleteStocktakeResult(2, 1, 1, 0), result);
        Assert.Equal((_store, _room, "Poor", "Missing"), ((await Get(moved)).LocationId, (await Get(stray)).LocationId, (await Get(worn)).Condition, (await Get(missing)).Status));
        Assert.Equal(("Available", "Available"), ((await Get(left)).Status, (await Get(lost)).Status));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Do(_admin, s, "cancel")).StatusCode);

        var report = await Read<ReportData>(await _officer.PostAsJsonAsync("/api/reports/stocktake-discrepancies/run", new { parameters = new { stocktake = s.Name } }, Ct));
        Assert.Equal(6, report.Rows.Count);
    }

    [Fact]
    public async Task Assets_moved_during_the_count_are_not_overwritten()
    {
        Guid counted = await Asset(_room), waiting = await Asset(_room), elsewhere = await Node("locations");
        var s = await Start();
        await Count(s, new(AssetId: counted, LocationId: _store));
        await Edit(counted, elsewhere);
        await Edit(waiting, elsewhere);
        await Read<StocktakeDto>(await Do(_officer, s, "review"));
        Assert.Equal(new CompleteStocktakeResult(0, 0, 0, 2), await Read<CompleteStocktakeResult>(await Do(_admin, s, "complete", new CompleteStocktakeRequest())));
        Assert.Equal((elsewhere, "Available"), ((await Get(counted)).LocationId, (await Get(waiting)).Status));
    }

    [Fact]
    public async Task People_scanning_the_same_things_at_once_count_each_once()
    {
        var assets = new List<Guid>();
        for (var i = 0; i < 4; i++) assets.Add(await Asset(_room));
        var stray = await Asset(null);
        var s = await Start();
        var requests = assets.Append(stray).SelectMany(a => Enumerable.Repeat(new CountRequest(AssetId: a, LocationId: _room), 4)).Concat(Enumerable.Repeat(new CountRequest("X-1"), 4));
        var results = await Task.WhenAll(requests.Select(r => Count(s, r)));
        Assert.Equal(6, results.Count(r => !r.CountedBefore));
        var progress = (await _officer.GetFromJsonAsync<StocktakeDto>($"/api/stocktakes/{s.Id}", Ct))!.Progress;
        Assert.Equal(new StocktakeProgress(4, 4, 0, 0, 0, 1, 1, 100), progress);
    }

    [Fact]
    public async Task Shared_serial_numbers_ask_which_asset_was_meant()
    {
        var serial = "SN" + Guid.NewGuid().ToString("N")[..8];
        Guid a = await Asset(_room, serial: serial), b = await Asset(_room, serial: serial);
        var s = await Start();
        var ask = await Count(s, new(Code: serial, LocationId: _room));
        Assert.Null(ask.Item);
        Assert.Equal(2, ask.Choices.Count);
        await Count(s, new(AssetId: a, LocationId: _room));
        Assert.Equal(b, (await Count(s, new(Code: serial, LocationId: _room))).Item!.AssetId); // only one still waiting
    }

    [Fact]
    public async Task A_mistaken_count_can_be_undone()
    {
        var asset = await Asset(_room);
        var s = await Start();
        var expected = (await Count(s, new(AssetId: asset, LocationId: _room))).Item!;
        var unknown = (await Count(s, new(Code: "TYPO"))).Item!;
        foreach (var item in new[] { expected, unknown })
            Assert.Equal(HttpStatusCode.NoContent, (await _officer.DeleteAsync($"/api/stocktakes/{s.Id}/items/{item.Id}/count", Ct)).StatusCode);
        Assert.Equal(new StocktakeProgress(1, 0, 1, 0, 0, 0, 0, 0), (await _officer.GetFromJsonAsync<StocktakeDto>($"/api/stocktakes/{s.Id}", Ct))!.Progress);
    }

    [Fact]
    public async Task Permissions_departments_and_versions_are_enforced()
    {
        var mine = await Node("departments");
        await Asset(_room, department: mine);
        await Asset(_room);
        var s = await Start();
        Assert.Equal(2, s.Progress.Expected);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("Read-only User")).GetAsync("/api/stocktakes", Ct)).StatusCode);
        var scoped = await api.As("Stocktake Officer", mine);
        Assert.Equal(HttpStatusCode.NotFound, (await scoped.GetAsync($"/api/stocktakes/{s.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await scoped.PostAsJsonAsync("/api/stocktakes", new StocktakeInput("All"), Ct)).StatusCode);
        var own = await Read<StocktakeDto>(await scoped.PostAsJsonAsync("/api/stocktakes", new StocktakeInput("Mine", DepartmentId: mine), Ct));
        Assert.Equal(1, own.Progress.Expected);
        Assert.Equal(HttpStatusCode.Conflict, (await Do(_officer, s, "review", version: 99)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _officer.PostAsJsonAsync("/api/stocktakes", new StocktakeInput("Empty", await Node("locations")), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _officer.PostAsJsonAsync($"/api/stocktakes/{s.Id}/counts", new CountRequest(), Ct)).StatusCode);
    }
}
