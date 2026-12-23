using System.Net;
using System.Net.Http.Json;
using Custodia.Contracts;
using Custodia.Domain.Custody;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class CustodyTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private HttpClient _admin = null!;
    private Guid _laptops, _phones;
    private Dictionary<string, Guid> _statuses = null!;

    public async ValueTask InitializeAsync()
    {
        _admin = await api.As("System Administrator");
        _statuses = (await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.ToDictionary(s => s.Name, s => s.Id);
        (_laptops, _phones) = (await Node("categories"), await Node("categories"));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task Refused(HttpResponseMessage response, string contains, int status = 422)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True((int)response.StatusCode == status && body.Contains(contains), $"{response.StatusCode}: {body}");
    }

    private async Task<Guid> Node(string route) => (await Read<NodeDto>(await _admin.PostAsJsonAsync($"/api/{route}", new NodeInput("N" + Guid.NewGuid().ToString("N")[..8]), Ct))).Id;
    private async Task<Guid> Person(Guid? department = null) => (await Read<PersonDto>(await _admin.PostAsJsonAsync("/api/people", new PersonInput("Sam " + Guid.NewGuid().ToString("N")[..6], DepartmentId: department), Ct))).Id;
    private async Task<Guid> Asset(string status = "Available", Guid? category = null, Guid? holder = null, Guid? department = null) => (await Read<RecordVersion>(await _admin.PostAsJsonAsync("/api/assets",
        new AssetInput("L" + Guid.NewGuid().ToString("N")[..10], "Laptop", category ?? _laptops, _statuses[status], CustodianId: holder, DepartmentId: department), Ct))).Id;
    private async Task<AssetSummary> Get(Guid id) => (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{id}", Ct))!.Summary;

    private async Task<HttpResponseMessage> Post(string url, object? body = null, int? version = null, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await (client ?? _admin).SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> TryBook(Guid asset, Guid person, int from, int due, bool now = false) => Post("/api/loans", new LoanInput(asset, person, Today.AddDays(due), Today.AddDays(from), now));
    private async Task<LoanDto> Book(Guid asset, Guid person, int from, int due, bool now = false) => await Read<LoanDto>(await TryBook(asset, person, from, due, now));

    [Fact]
    public async Task Reservation_becomes_a_loan_and_comes_back()
    {
        Guid asset = await Asset(), person = await Person(), store = await Node("locations");
        var loan = await Book(asset, person, 0, 7);
        Assert.Equal(("Reserved", "Available"), (loan.Status, (await Get(asset)).Status));
        loan = await Read<LoanDto>(await Post($"/api/loans/{loan.Id}/lend", version: loan.Version));
        Assert.Equal(("OnLoan", "On loan", person), (loan.Status, (await Get(asset)).Status, (await Get(asset)).CustodianId!.Value));
        loan = await Read<LoanDto>(await Post($"/api/loans/{loan.Id}/confirm", version: loan.Version));
        Assert.NotNull(loan.ConfirmedAt);
        loan = await Read<LoanDto>(await Post($"/api/loans/{loan.Id}/extend", new ExtendLoanRequest(Today.AddDays(14)), loan.Version));
        await Refused(await Post($"/api/loans/{loan.Id}/return", version: 1), "conflict", 409);
        loan = await Read<LoanDto>(await Post($"/api/loans/{loan.Id}/return", new ReturnLoanRequest(store, "Fair", "Fine"), loan.Version));
        var after = await Get(asset);
        Assert.Equal(("Returned", "Available", null, store, "Fair"), (loan.Status, after.Status, after.CustodianId, after.LocationId, after.Condition));
        await Refused(await Post($"/api/loans/{loan.Id}/return", version: loan.Version), "not on loan");
    }

    [Fact]
    public async Task Overlapping_dates_are_refused_and_back_to_back_ones_allowed()
    {
        Guid asset = await Asset(), person = await Person();
        await Book(asset, person, 10, 20);
        foreach (var (from, due) in new[] { (5, 10), (20, 25), (12, 15), (0, 30) }) await Refused(await TryBook(asset, person, from, due), "Already booked");
        await Refused(await TryBook(asset, person, 0, 12, now: true), "Already booked");
        var early = await Book(asset, person, 0, 9, now: true);
        await Book(asset, person, 21, 30);
        await Refused(await Post($"/api/loans/{early.Id}/extend", new ExtendLoanRequest(Today.AddDays(10)), early.Version), "Already booked");
        await Refused(await TryBook(asset, person, -1, 3), "past");
        await Refused(await TryBook(asset, person, 40, 39), "before the start");
    }

    [Fact]
    public async Task Only_one_of_many_simultaneous_bookings_wins()
    {
        Guid asset = await Asset(), person = await Person();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => TryBook(asset, person, 0, 5, now: i % 2 == 0)));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.All(results.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode));
    }

    [Fact]
    public async Task Overdue_loans_are_listed_and_block_new_bookings()
    {
        Guid asset = await Asset(), person = await Person();
        var loan = await Book(asset, person, 0, 3, now: true);
        await using (var db = api.Database.Open())
            await db.Loans.Where(l => l.Id == loan.Id).ExecuteUpdateAsync(l => l.SetProperty(x => x.From, Today.AddDays(-9)).SetProperty(x => x.Due, Today.AddDays(-2)), Ct);
        var overdue = await _admin.GetFromJsonAsync<Page<LoanDto>>($"/api/loans?show=overdue&personId={person}", Ct);
        Assert.True(Assert.Single(overdue!.Items).IsOverdue);
        await Refused(await TryBook(asset, person, 0, 5), "Already booked");
        await Book(asset, person, 1, 5); // tomorrow onwards may still be reserved
    }

    [Fact]
    public async Task Loans_are_searched_filtered_sorted_and_paged()
    {
        var key = "Q" + Guid.NewGuid().ToString("N")[..6];
        var mine = await Node("departments");
        async Task<Guid> Holder(string name, string? email = null, string? number = null) =>
            (await Read<PersonDto>(await _admin.PostAsJsonAsync("/api/people", new PersonInput($"{key} {name}", email, number), Ct))).Id;
        async Task<Guid> Thing(string tag, string serial, Guid? department = null) => (await Read<RecordVersion>(await _admin.PostAsJsonAsync("/api/assets",
            new AssetInput($"{key}-{tag}", "Projector", _laptops, _statuses["Available"], SerialNumber: serial, DepartmentId: department), Ct))).Id;
        Guid ann = await Holder("Ann", $"{key}.ann@example.com", $"E{key}7"), bob = await Holder("Bob");
        await Book(await Thing("1", $"SN{key}X", mine), ann, 0, 3, now: true);
        await Book(await Thing("2", "other"), bob, 0, 30, now: true);
        await Book(await Thing("3", "other"), bob, 2, 9);
        var back = await Book(await Thing("4", "other"), bob, 0, 1, now: true);
        await Read<LoanDto>(await Post($"/api/loans/{back.Id}/return", version: back.Version));

        async Task<string> Tags(string query, HttpClient? client = null) =>
            string.Join(",", (await (client ?? _admin).GetFromJsonAsync<Page<LoanDto>>($"/api/loans?{query}", Ct))!.Items.Select(l => l.AssetTag[(key.Length + 1)..]));
        Assert.Equal("1,3,2", await Tags($"search={key}"));
        foreach (var by in new[] { $"{key}-1", $"sn{key}x", $"{key} ann", $"{key}.ann@EXAMPLE", $"e{key}7", $"projector {key} ann" }) Assert.Equal("1", await Tags("search=" + Uri.EscapeDataString(by.ToLowerInvariant())));
        Assert.Equal("1,2", await Tags($"search={key}&show=onloan"));
        Assert.Equal("1", await Tags($"search={key}&show=duesoon"));
        Assert.Equal("3", await Tags($"search={key}&show=reserved"));
        Assert.Equal("4", await Tags($"search={key}&show=returned"));
        Assert.Equal("4,3,2,1", await Tags($"search={key}&show=all&sort=tag&descending=true"));
        Assert.Equal("3", await Tags($"search={key}&show=all&sort=tag&page=2&pageSize=2").ContinueWith(t => t.Result.Split(',')[0], Ct));
        Assert.Equal("1", await Tags($"search={key}&show=all", await api.As("Department Manager", mine)));
        await Refused(await _admin.GetAsync("/api/loans?sort=password", Ct), "cannot be sorted");
    }

    [Fact]
    public async Task A_loan_cannot_be_bypassed_by_other_edits()
    {
        Guid asset = await Asset(), person = await Person(), other = await Person();
        await Book(asset, person, 0, 5, now: true);
        var a = await Get(asset);
        await Refused(await Post($"/api/assets/{asset}/assign", new AssignRequest(other, null), a.Version), "on loan");
        await Refused(await Post("/api/assets/bulk", new BulkEditRequest([new(asset, a.Version)], CustodianId: other)), "on loan");
        var edit = new HttpRequestMessage(HttpMethod.Put, $"/api/assets/{asset}") { Content = JsonContent.Create(new AssetInput(a.Tag, a.Name, a.CategoryId, a.StatusId)) };
        edit.Headers.TryAddWithoutValidation("If-Match", $"\"{a.Version}\"");
        await Refused(await _admin.SendAsync(edit, Ct), "on loan");
        // Returning the asset directly also closes its loan.
        await Read<RecordVersion>(await Post($"/api/assets/{asset}/return", new ReturnRequest(null, null), a.Version));
        await using var db = api.Database.Open();
        Assert.Equal(LoanStatus.Returned, (await db.Loans.SingleAsync(l => l.AssetId == asset, Ct)).Status);
    }

    [Fact]
    public async Task Unavailable_assets_cannot_be_lent()
    {
        var person = await Person();
        foreach (var status in new[] { "Missing", "Retired", "Under repair" }) await Refused(await TryBook(await Asset(status), person, 0, 5, now: true), "not available");
        await Refused(await TryBook(await Asset("Assigned", holder: person), person, 0, 5, now: true), "not available");
        await Refused(await TryBook(await Asset(), Guid.NewGuid(), 0, 5), "person");
    }

    [Fact]
    public async Task Onboarding_checklist_hands_over_assets_and_tracks_progress()
    {
        var kit = await Read<KitDto>(await Post("/api/kits", new KitInput("Office " + Guid.NewGuid().ToString("N")[..6], [new("Laptop", _laptops), new("Phone", _phones), new("Building access"), new("Headset", _phones)])));
        var person = await Person();
        Guid laptop = await Asset(), taken = await Asset("Assigned", holder: await Person()), broken = await Asset("Under repair");
        var list = await Read<ChecklistDto>(await Post("/api/checklists", new ChecklistInput("Onboarding", person, kit.Id, Today.AddDays(3))));
        Assert.Equal((0, 4, "Open"), (list.Done, list.Total, list.Status));
        Task<HttpResponseMessage> Tick(int item, Guid? asset) => Post($"/api/checklists/{list.Id}/items/{list.Items[item].Id}/complete", new CompleteItemRequest(asset));

        await Refused(await Tick(0, null), "Choose the asset");
        await Refused(await Tick(0, taken), "someone else");
        await Refused(await Tick(0, broken), "cannot be assigned");
        await Refused(await Tick(1, laptop), "not the kind");
        await Read<ChecklistDto>(await Tick(0, laptop));
        await Refused(await Tick(0, laptop), "already closed");
        await Read<ChecklistDto>(await Tick(2, null));
        Assert.Equal((person, "Assigned"), ((await Get(laptop)).CustodianId!.Value, (await Get(laptop)).Status));
        await Refused(await Post($"/api/checklists/{list.Id}/complete"), "2 item(s) are still open");
        await Read<ChecklistDto>(await Tick(1, await Asset(category: _phones)));
        await Refused(await Post($"/api/checklists/{list.Id}/items/{list.Items[3].Id}/skip", new SkipItemRequest("")), "Reason");
        var done = await Read<ChecklistDto>(await Post($"/api/checklists/{list.Id}/items/{list.Items[3].Id}/skip", new SkipItemRequest("Has their own")));
        Assert.Equal((4, 4), (done.Done, done.Total));
        Assert.Equal("Completed", (await Read<ChecklistDto>(await Post($"/api/checklists/{list.Id}/complete"))).Status);
    }

    [Fact]
    public async Task Checklists_are_searched_filtered_and_sorted()
    {
        var key = "C" + Guid.NewGuid().ToString("N")[..6];
        var mine = await Node("departments");
        var kit = await Read<KitDto>(await Post("/api/kits", new KitInput(key, [new("Pass"), new("Key")])));
        async Task<ChecklistDto> Start(string name, int? due, Guid? department = null, string kind = "Onboarding")
        {
            var person = await Read<PersonDto>(await _admin.PostAsJsonAsync("/api/people", new PersonInput($"{key} {name}", ExternalId: $"{key}{name}", DepartmentId: department), Ct));
            if (kind == "Return") await Asset("Assigned", holder: person.Id);
            return await Read<ChecklistDto>(await Post("/api/checklists", new ChecklistInput(kind, person.Id, kind == "Return" ? null : kit.Id, due is { } d ? Today.AddDays(d) : null)));
        }
        await Start("Late", -3, mine);
        var ann = await Start("Ann", 5);
        await Start("Never", null);
        await Start("Leaver", 9, kind: "Return");
        await Read<ChecklistDto>(await Post($"/api/checklists/{(await Start("Gone", 1)).Id}/cancel"));
        await Read<ChecklistDto>(await Post($"/api/checklists/{ann.Id}/items/{ann.Items[0].Id}/skip", new SkipItemRequest("Has one")));

        async Task<List<ChecklistSummary>> Find(string query, HttpClient? client = null) =>
            [.. (await (client ?? _admin).GetFromJsonAsync<Page<ChecklistSummary>>($"/api/checklists/search?{query}", Ct))!.Items];
        async Task<string> Names(string query, HttpClient? client = null) => string.Join(",", (await Find(query, client)).Select(c => c.Person[(key.Length + 1)..]));
        Assert.Equal("Late,Ann,Leaver,Never", await Names($"search={key}"));
        Assert.Equal("Leaver,Ann,Late,Never", await Names($"search={key}&descending=true"));
        Assert.Equal("Late", await Names($"search={key}&show=overdue"));
        Assert.Equal("Gone", await Names($"search={key}&show=finished"));
        Assert.Equal("Leaver", await Names($"search={key}&kind=Return"));
        Assert.Equal("Ann", await Names($"search={key}ann"));
        Assert.Equal((1, 2, false), (await Find($"search={key}%20ann")) is [var a] ? (a.Done, a.Total, a.IsOverdue) : default);
        Assert.Equal("Late", await Names($"search={key}&show=all", await api.As("Department Manager", mine)));
        await Refused(await _admin.GetAsync("/api/checklists/search?show=nope", Ct), "Show must be");
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.As("Read-only User")).GetAsync("/api/checklists/search", Ct)).StatusCode);
    }

    [Fact]
    public async Task Return_checklist_covers_everything_the_person_holds()
    {
        Guid person = await Person(), store = await Node("locations");
        Guid a = await Asset("Assigned", holder: person), lent = await Asset();
        await Book(lent, person, 0, 5, now: true);
        var list = await Read<ChecklistDto>(await Post("/api/checklists", new ChecklistInput("Return", person)));
        Assert.Equal(2, list.Total);
        foreach (var item in list.Items) await Read<ChecklistDto>(await Post($"/api/checklists/{list.Id}/items/{item.Id}/complete", new CompleteItemRequest(LocationId: store, Condition: "Good")));
        Assert.Equal((null, store, null), ((await Get(a)).CustodianId, (await Get(a)).LocationId, (await Get(lent)).CustodianId));
        Assert.Equal(0, (await _admin.GetFromJsonAsync<Page<LoanDto>>($"/api/loans?personId={person}", Ct))!.Total);

        // Something new was handed over after the list was made.
        await Asset("Assigned", holder: person);
        await Refused(await Post($"/api/checklists/{list.Id}/complete"), "Refresh the list");
        var refreshed = await Read<ChecklistDto>(await Post($"/api/checklists/{list.Id}/refresh"));
        Assert.Equal((2, 3), (refreshed.Done, refreshed.Total));
        await Refused(await Post("/api/checklists", new ChecklistInput("Return", await Person())), "nothing to return");
    }

    [Fact]
    public async Task Two_people_ticking_the_same_item_hand_over_one_asset()
    {
        var kit = await Read<KitDto>(await Post("/api/kits", new KitInput("K" + Guid.NewGuid().ToString("N")[..6], [new("Laptop", _laptops)])));
        var person = await Person();
        var list = await Read<ChecklistDto>(await Post("/api/checklists", new ChecklistInput("Onboarding", person, kit.Id)));
        var assets = new[] { await Asset(), await Asset(), await Asset() };
        var results = await Task.WhenAll(assets.Select(a => Post($"/api/checklists/{list.Id}/items/{list.Items[0].Id}/complete", new CompleteItemRequest(a))));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, (await _admin.GetFromJsonAsync<Page<AssetSummary>>($"/api/assets?custodianId={person}", Ct))!.Total);
    }

    [Fact]
    public async Task Permissions_and_departments_are_enforced()
    {
        var mine = await Node("departments");
        Guid asset = await Asset(), person = await Person(), own = await Asset("Assigned", holder: person, department: mine);
        var loan = await Book(asset, person, 0, 5);
        var manager = await api.As("Department Manager", mine);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/loans/{loan.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post($"/api/loans/{loan.Id}/cancel", version: 1, client: manager)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/api/loans", new LoanInput(asset, person, Today), client: manager)).StatusCode);
        await Refused(await Post("/api/checklists", new ChecklistInput("Return", person), client: manager), "person does not exist");
        var viewer = await api.As("Read-only User");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/api/loans", new LoanInput(asset, person, Today), client: viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/checklists", Ct)).StatusCode);
        Assert.Equal(person, (await Get(own)).CustodianId);
    }
}
