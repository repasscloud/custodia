using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Custodia.Contracts;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Microsoft365;
using Custodia.Infrastructure.People;
using Custodia.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>Answers like Microsoft Graph, two people to a page.</summary>
public sealed class DirectoryServer : IAsyncLifetime
{
    public const string Secret = "directory-secret";
    private readonly WebApplication _app;
    public string Address { get; private set; } = "";
    public Dictionary<string, List<Dictionary<string, object?>>> Groups { get; } = [];
    /// <summary>Fails from this page on.</summary>
    public int? BreakAt { get; set; }
    public string? NextLink { get; set; }
    public List<string> Asked { get; } = [];

    public static Dictionary<string, object?> User(string id, string? name, string? mail = null, string? number = null, string? department = null, object? enabled = null) => new()
    {
        ["id"] = id, ["displayName"] = name, ["mail"] = mail, ["userPrincipalName"] = mail is null ? $"{id}@login.example.com" : mail, ["employeeId"] = number, ["department"] = department,
        ["accountEnabled"] = name is null ? null : enabled ?? true,
    };

    public DirectoryServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost("/{tenant}/oauth2/v2.0/token", async (HttpRequest request) => (await request.ReadFormAsync())["client_secret"] == Secret
            ? Results.Json(new { access_token = "tok" })
            : Results.Json(new { error = "invalid_client", error_description = "AADSTS7000215: Invalid client secret provided." }, statusCode: 401));
        _app.MapGet("/v1.0/groups", (HttpRequest request) =>
        {
            Assert.Equal(("Bearer tok", "eventual", "true"), (request.Headers.Authorization.ToString(), request.Headers["ConsistencyLevel"].ToString(), request.Query["$count"].ToString()));
            Asked.Add(request.Query["$search"].ToString());
            return new { value = Groups.Keys.Select(id => new { id, displayName = "Group " + id[..4] }) };
        });
        _app.MapGet("/v1.0/groups/{id}/transitiveMembers/microsoft.graph.user", (string id, HttpRequest request, int page = 0) =>
        {
            Assert.Equal("eventual", request.Headers["ConsistencyLevel"].ToString());
            if (!Groups.TryGetValue(id, out var users)) return Results.Json(new { error = new { code = "Request_ResourceNotFound" } }, statusCode: 404);
            if (page >= BreakAt) return Results.Json(new { error = new { code = "ServiceUnavailable" } }, statusCode: 503);
            var body = new Dictionary<string, object> { ["value"] = users.Skip(page * 2).Take(2) };
            if (users.Count > (page + 1) * 2) body["@odata.nextLink"] = NextLink ?? $"{Address}{request.Path}?page={page + 1}";
            return Results.Json(body);
        });
    }

    public async ValueTask InitializeAsync()
    {
        await _app.StartAsync();
        Address = _app.Urls.Single();
    }
    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

public sealed class DirectoryTests(ApiFixture api, DirectoryServer directory) : IClassFixture<ApiFixture>, IClassFixture<DirectoryServer>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Group = "aaaa1111-0000-0000-0000-000000000001", Other = "bbbb1111-0000-0000-0000-000000000002";
    private static readonly DirectorySettingsInput Input = new("11111111-0000-0000-0000-000000000000", "22222222-0000-0000-0000-000000000000", DirectoryServer.Secret,
        Groups: [new(Group, "Staff"), new(Other, "Contractors")]);
    private HttpClient _admin = null!;

    public async ValueTask InitializeAsync()
    {
        directory.Groups.Clear();
        (directory.BreakAt, directory.NextLink) = (null, null);
        directory.Groups[Group] = [];
        directory.Groups[Other] = [];
        await using (var db = api.Database.Open())
        {
            await db.ServerSettings.ExecuteDeleteAsync(Ct);
            await db.DirectorySyncs.ExecuteDeleteAsync(Ct);
            await db.Assets.ExecuteUpdateAsync(s => s.SetProperty(a => a.CustodianId, (Guid?)null), Ct);
            await db.People.ExecuteDeleteAsync(Ct);
        }
        await api.RestartAsync(new() { ["Microsoft:LoginUrl"] = directory.Address, ["Microsoft:GraphUrl"] = directory.Address });
        _admin = await api.As("System Administrator");
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<(int Status, string Body)> Save(DirectorySettingsInput input, int version, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/settings/directory") { Content = JsonContent.Create(input) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        var response = await (client ?? _admin).SendAsync(request, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }
    private async Task<DirectoryPreviewDto> Preview() => await Read<DirectoryPreviewDto>(await _admin.PostAsync("/api/directory/preview", null, Ct));
    private Task<HttpResponseMessage> Import(string token) => _admin.PostAsJsonAsync("/api/directory/import", new DirectoryImportRequest(token), Ct);
    private async Task<DirectoryRunDto> PreviewAndImport() => await Read<DirectoryRunDto>(await Import((await Preview()).Token));
    private async Task<PersonDto> AddPerson(string name, string? email = null, string? number = null, Guid? department = null) =>
        await Read<PersonDto>(await _admin.PostAsJsonAsync("/api/people", new PersonInput(name, email, number, department), Ct));
    private async Task<Dictionary<string, PersonDto>> People() =>
        (await _admin.GetFromJsonAsync<Page<PersonDto>>("/api/people?includeInactive=true&pageSize=100", Ct))!.Items.ToDictionary(p => p.Name);

    [Fact]
    public async Task People_are_previewed_then_added_linked_updated_and_made_inactive()
    {
        var name = "Finance " + Guid.NewGuid().ToString("N");
        var finance = (await Read<JsonElement>(await _admin.PostAsJsonAsync("/api/departments", new { name }, Ct))).GetProperty("id").GetGuid();
        var typed = await AddPerson("Ann Typed", "ANN@example.com", "E1");
        var byHand = await AddPerson("Typed By Hand");
        // Ann is on both groups; the third page proves paging works; Dee's account is off.
        directory.Groups[Group] = [DirectoryServer.User("ann", " Ann Smith ", "ann@example.com", department: name.ToUpperInvariant()), DirectoryServer.User("bob", "Bob", department: "Nowhere"),
            DirectoryServer.User("cat", "Cat", "cat@example.com", "E3"), DirectoryServer.User("dee", "Dee", enabled: false), DirectoryServer.User("eve", "Eve")];
        directory.Groups[Other] = [DirectoryServer.User("ann", " Ann Smith ", "ann@example.com", department: name.ToUpperInvariant())];
        Assert.Equal(204, (await Save(Input, 0)).Status);

        var users = await UserCount();
        var preview = await Preview();
        Assert.Equal((5, 3, 1, 0, 0, 0), (preview.Found, preview.Add, preview.Link, preview.Update, preview.Return, preview.Leave));
        Assert.Equal(["Nowhere"], preview.UnknownDepartments);
        Assert.Equal(2, (await People()).Count); // a preview changes nothing

        var run = await Read<DirectoryRunDto>(await Import(preview.Token));
        Assert.Equal((3, 1, 0, null, false), (run.Added, run.Updated, run.Left, run.Problem, run.Daily));
        var people = await People();
        Assert.Equal((typed.Id, "ann@example.com", "E1", finance, true), (people["Ann Smith"].Id, people["Ann Smith"].Email, people["Ann Smith"].ExternalId, people["Ann Smith"].DepartmentId, people["Ann Smith"].FromDirectory));
        Assert.Equal(("bob@login.example.com", null), (people["Bob"].Email, people["Bob"].DepartmentId));
        Assert.False(people.ContainsKey("Dee"));
        Assert.Equal(users, await UserCount()); // nobody gets a login
        Assert.Empty((await Preview()).Changes);
        Assert.Equal(HttpStatusCode.Conflict, (await Import(preview.Token)).StatusCode); // the same preview cannot be used twice

        // Bob leaves the groups while holding an asset, Cat's account is turned off, and Eve is renamed.
        var asset = await StorageTests.NewAsset(_admin);
        await using (var db = api.Database.Open()) await db.Assets.Where(a => a.Id == asset).ExecuteUpdateAsync(s => s.SetProperty(a => a.CustodianId, people["Bob"].Id), Ct);
        directory.Groups[Group] = [directory.Groups[Group][0], DirectoryServer.User("cat", "Cat", "cat@example.com", "E3", enabled: false), DirectoryServer.User("eve", "Eve Jones")];
        preview = await Preview();
        Assert.Equal((0, 1, 2, 1), (preview.Add, preview.Update, preview.Leave, preview.LeaversWithAssets));
        Assert.Equal(("Leave", "Bob", 1), (preview.Changes[0].Action, preview.Changes[0].Name, preview.Changes[0].AssetsHeld));
        await Read<DirectoryRunDto>(await Import(preview.Token));
        people = await People();
        Assert.Equal((false, false, true, true), (people["Bob"].IsActive, people["Cat"].IsActive, people["Eve Jones"].IsActive, people["Typed By Hand"].IsActive));
        var reminder = Assert.Single((await _admin.GetFromJsonAsync<List<ReminderDto>>("/api/reminders", Ct))!, r => r.Type == "Leaver");
        Assert.Equal(asset, reminder.AssetId);
        Assert.Contains("Bob", reminder.Title);
        await using (var db = api.Database.Open()) Assert.Equal(people["Bob"].Id, (await db.Assets.SingleAsync(a => a.Id == asset, Ct)).CustodianId);

        directory.Groups[Group].Add(DirectoryServer.User("bob", "Bob"));
        Assert.Equal(1, (await Preview()).Return);
        await PreviewAndImport();
        Assert.True((await People())["Bob"].IsActive);
        Assert.Equal(byHand.Version, (await People())["Typed By Hand"].Version);
    }

    private async Task<int> UserCount()
    {
        await using var db = api.Database.Open();
        return await db.Users.CountAsync(Ct);
    }

    [Fact]
    public async Task An_import_does_exactly_what_was_previewed()
    {
        directory.Groups[Group] = [DirectoryServer.User("ann", "Ann")];
        await Save(Input, 0);
        var token = (await Preview()).Token;
        directory.Groups[Group].Add(DirectoryServer.User("bob", "Bob"));
        Assert.Equal(HttpStatusCode.Conflict, (await Import(token)).StatusCode);
        Assert.Empty(await People());
        await PreviewAndImport();

        // Someone editing a person between the preview and the import counts as a change too.
        directory.Groups[Group][0] = DirectoryServer.User("ann", "Ann Two");
        token = (await Preview()).Token;
        await using (var db = api.Database.Open())
        {
            (await db.People.SingleAsync(p => p.Name == "Ann", Ct)).Update("Ann Edited", null, null, null);
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await Import(token)).StatusCode);

        // So does an asset handed to someone who is leaving, because the preview warned only about what they held then.
        await PreviewAndImport();
        directory.Groups[Group].RemoveAt(1);
        var preview = await Preview();
        Assert.Equal((1, 0), (preview.Leave, preview.LeaversWithAssets));
        var (asset, bob) = (await StorageTests.NewAsset(_admin), (await People())["Bob"]);
        await using (var db = api.Database.Open()) await db.Assets.Where(a => a.Id == asset).ExecuteUpdateAsync(s => s.SetProperty(a => a.CustodianId, bob.Id), Ct);
        Assert.Equal(HttpStatusCode.Conflict, (await Import(preview.Token)).StatusCode);
        Assert.True((await People())["Bob"].IsActive);
        Assert.Equal(1, (await Preview()).LeaversWithAssets);
    }

    [Fact]
    public async Task People_who_could_be_several_records_are_left_alone()
    {
        await AddPerson("One", "same@example.com");
        await AddPerson("Two", "same@example.com");
        await AddPerson("Three", number: "E9");
        directory.Groups[Group] = [DirectoryServer.User("a", "Shared", "same@example.com"), DirectoryServer.User("b", "First", number: "E9"), DirectoryServer.User("c", "Second", number: "E9")];
        await Save(Input, 0);
        var preview = await Preview();
        Assert.Empty(preview.Changes);
        Assert.Equal(3, preview.Unclear.Count);
    }

    [Theory]
    [InlineData("partial", "could not complete")]
    [InlineData("empty", "nobody")]
    [InlineData("hidden", "User.Read.All")]
    [InlineData("elsewhere", "unexpected")]
    [InlineData("group", "could not find")]
    public async Task A_doubtful_answer_never_looks_like_people_leaving(string problem, string expected)
    {
        directory.Groups[Group] = [DirectoryServer.User("a", "A"), DirectoryServer.User("b", "B"), DirectoryServer.User("c", "C")];
        await Save(Input, 0);
        await PreviewAndImport();
        if (problem == "partial") directory.BreakAt = 1;
        if (problem == "empty") directory.Groups[Group] = [];
        if (problem == "hidden") directory.Groups[Group][2] = DirectoryServer.User("c", null);
        if (problem == "elsewhere") directory.NextLink = "https://evil.example.com/steal";
        if (problem == "group") directory.Groups.Remove(Group);
        var response = await _admin.PostAsync("/api/directory/preview", null, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(expected, await response.Content.ReadAsStringAsync(Ct));
        Assert.All((await People()).Values, p => Assert.True(p.IsActive));
    }

    private async Task<DirectorySync?> Daily(DirectorySettings settings, int hour = 3, int day = 0)
    {
        var clock = new Clock(new DateTimeOffset(2026, 5, 1 + day, hour, 0, 0, TimeSpan.Zero));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Microsoft:LoginUrl"] = directory.Address, ["Microsoft:GraphUrl"] = directory.Address }).Build();
        await using var db = api.Database.Open();
        return await new DailyDirectorySync(db, new DirectoryImport(db, new MicrosoftGraph(new HttpClient(), configuration), clock), new OrganisationCalendar(clock, TimeZoneInfo.Utc), clock).RunAsync(settings, Ct);
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    [Fact]
    public async Task The_daily_import_runs_once_and_stops_if_too_many_people_would_leave()
    {
        var settings = new DirectorySettings { TenantId = Input.TenantId, ClientId = Input.ClientId, Secret = Input.Secret, Daily = true, Groups = [new(Group, "Staff")] };
        directory.Groups[Group] = [.. Enumerable.Range(0, 12).Select(i => DirectoryServer.User($"u{i}", $"Person {i:00}"))];
        Assert.Null(await Daily(settings with { Daily = false }));
        Assert.Null(await Daily(settings, hour: 1));
        var runs = await Task.WhenAll(Daily(settings), Daily(settings), Daily(settings)); // several servers at once
        Assert.Equal(12, Assert.Single(runs, r => r is not null)!.Added);
        Assert.Null(await Daily(settings, hour: 9));

        directory.Groups[Group].RemoveRange(0, 4);
        var stopped = await Daily(settings, day: 1);
        Assert.Contains("4 of 12", stopped!.Problem);
        Assert.All((await People()).Values, p => Assert.True(p.IsActive));
        directory.BreakAt = 0;
        Assert.Contains("could not complete", (await Daily(settings, day: 2))!.Problem);
        directory.BreakAt = null;
        directory.Groups[Group].Add(DirectoryServer.User("u0", "Person 00"));
        Assert.Equal((3, null), ((await Daily(settings, day: 3))!.Left, (await LastRun())!.Problem));

        // A person who has seen the preview may still make the bigger change.
        await Save(Input, 0);
        directory.Groups[Group].RemoveRange(0, 5);
        Assert.Equal(5, (await PreviewAndImport()).Left);
    }
    private async Task<DirectoryRunDto?> LastRun() => (await _admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.Directory.LastRun;

    [Fact]
    public async Task Settings_are_checked_with_microsoft_and_the_secret_stays_hidden()
    {
        Assert.Contains("not its ID", (await Save(Input with { Secret = "wrong" }, 0)).Body);
        Assert.Equal(422, (await Save(Input with { TenantId = "../x" }, 0)).Status);
        Assert.Equal(422, (await Save(Input with { Groups = [new("not-an-id", "x")] }, 0)).Status);
        Assert.Equal(204, (await Save(Input, 0)).Status);
        Assert.DoesNotContain(DirectoryServer.Secret, await _admin.GetStringAsync("/api/settings", Ct));
        Assert.Equal(204, (await Save(Input with { Secret = null, Daily = true }, 1)).Status);
        Assert.Equal(422, (await Save(Input with { Secret = null, TenantId = "33333333-0000-0000-0000-000000000000" }, 2)).Status);
        Assert.Equal(409, (await Save(Input, 1)).Status);

        var groups = await _admin.GetFromJsonAsync<List<DirectoryGroupDto>>("/api/directory/groups?search=" + Uri.EscapeDataString("Sta\"ff & co"), Ct);
        Assert.Equal([Group, Other], groups!.Select(g => g.Id));
        Assert.Equal("\"displayName:Staff & co\"", directory.Asked[^1]);
    }

    [Fact]
    public async Task Only_administrators_of_the_whole_organisation_may_import()
    {
        await Save(Input, 0);
        var department = (await Read<JsonElement>(await _admin.PostAsJsonAsync("/api/departments", new { name = "D" + Guid.NewGuid().ToString("N") }, Ct))).GetProperty("id").GetGuid();
        foreach (var client in new[] { await api.As("Asset Administrator"), await api.As("System Administrator", department) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/directory/preview", null, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/directory/import", new DirectoryImportRequest("x"), Ct)).StatusCode);
            Assert.Equal(403, (await Save(Input, 1, client)).Status);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().PostAsync("/api/directory/preview", null, Ct)).StatusCode);
    }
}
