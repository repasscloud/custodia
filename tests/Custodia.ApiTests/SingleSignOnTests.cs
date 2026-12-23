using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Access;
using DotNet.Testcontainers.Builders;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class SingleSignOnTests(ApiFixture api, SignInProvider provider) : IClassFixture<ApiFixture>, IClassFixture<SignInProvider>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Server = "http://localhost";
    private readonly string _verifier = SessionToken.Create();
    private HttpClient _admin = null!, _browser = null!;
    private Dictionary<string, Guid> _roles = [];

    public async ValueTask InitializeAsync()
    {
        api.InstallLicence(null);
        provider.UserInfo = null;
        _admin = await api.As("System Administrator");
        _browser = api.Browser();
        await using var db = api.Database.Open();
        _roles = await db.Roles.ToDictionaryAsync(r => r.Name, r => r.Id, Ct);
        await SetUp(Group("managers", "Asset Manager"), Group("viewers", "Read-only User"));
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private SsoGroupDto Group(string name, string role, Guid? department = null) => new(name, null, _roles[role], department);

    private SsoSettingsInput Input(params SsoGroupDto[] groups) => new(true, "Example", provider.Address, SignInProvider.ClientId, Server, SignInProvider.Secret, Groups: groups);

    private async Task SetUp(params SsoGroupDto[] groups) => Assert.Equal(204, (await Put(Input(groups))).Status);

    private async Task<(int Status, string Body)> Put(SsoSettingsInput input, HttpClient? by = null)
    {
        var version = (await _admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/settings/sso") { Content = JsonContent.Create(input) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        var response = await (by ?? _admin).SendAsync(request, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<Uri> Start(string returnTo = "web")
    {
        var response = await _browser.GetAsync($"/sign-in/start?return={returnTo}&challenge={SessionToken.Hash(_verifier)}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!;
    }

    /// <summary>The one-time code that the app is given.</summary>
    private async Task<string> Return((string Code, string State) answer)
    {
        var response = await _browser.GetAsync($"/sign-in/callback?code={answer.Code}&state={answer.State}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.OriginalString;
        Assert.StartsWith("/#sign-in=", location);
        return location["/#sign-in=".Length..];
    }

    private Task<HttpResponseMessage> Finish(string code, string? verifier = null) =>
        api.Anonymous().PostAsJsonAsync("/api/auth/sso/finish", new FinishSsoRequest(code, verifier ?? _verifier, "Test"), Ct);

    private static Dictionary<string, object> Person(string id, params string[] groups) =>
        new() { ["sub"] = id, ["name"] = "Sam Lee", ["preferred_username"] = $"{id}@example.com", ["groups"] = groups };

    private async Task<HttpResponseMessage> SignIn(Dictionary<string, object> claims) => await Finish(await Return(provider.SignIn(await Start(), claims)));

    private async Task<SignInResponse> SignedIn(Dictionary<string, object> claims)
    {
        var response = await SignIn(claims);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SignInResponse>(Ct))!;
    }

    private HttpClient With(string token)
    {
        var client = api.Anonymous();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static string NewId() => "p" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task First_sign_in_creates_an_account_and_later_ones_follow_the_permanent_id()
    {
        Assert.Equal("Example", (await api.Anonymous().GetFromJsonAsync<SignInOptions>("/api/auth/options", Ct))!.SingleSignOn);
        var id = NewId();
        var first = await SignedIn(Person(id, "other", "viewers"));
        Assert.Equal(("Read-only User", "Sam Lee", true), (first.User.Role, first.User.DisplayName, first.User.SingleSignOn));
        Assert.InRange(first.ExpiresAt, DateTimeOffset.UtcNow.AddHours(11.9), DateTimeOffset.UtcNow.AddHours(12.1));
        Assert.Equal(HttpStatusCode.OK, (await With(first.Token).GetAsync("/api/assets", Ct)).StatusCode);

        // A new name and email, and a second group: the first in the administrator's order wins.
        var moved = Person(id, "viewers", "managers");
        (moved["name"], moved["preferred_username"]) = ("Sam Jones", "jones@example.com");
        var second = await SignedIn(moved);
        Assert.Equal((first.User.Id, "Sam Jones", "Asset Manager"), (second.User.Id, second.User.DisplayName, second.User.Role));
    }

    [Fact]
    public async Task Ids_that_differ_only_by_case_are_different_people_and_may_be_long()
    {
        var id = NewId() + new string('x', 255 - NewId().Length); // the longest the standard allows
        Assert.Equal(255, id.Length);
        Dictionary<string, object> Named(string sub, string name) => new() { ["sub"] = sub, ["name"] = name, ["groups"] = new[] { "viewers" } };
        var lower = await SignedIn(Named(id, "Lower"));
        var upper = await SignedIn(Named(id.ToUpperInvariant(), "Upper"));
        Assert.NotEqual(lower.User.Id, upper.User.Id);
        Assert.Equal(lower.User.Id, (await SignedIn(Named(id, "Lower"))).User.Id);
    }

    [Fact]
    public async Task The_same_name_as_a_local_account_does_not_open_it()
    {
        var local = await api.AddUser("System Administrator");
        var claims = Person(NewId(), "viewers");
        claims["preferred_username"] = claims["email"] = local.UserName;
        var user = (await SignedIn(claims)).User;
        Assert.NotEqual(local.Id, user.Id);
        Assert.Equal("Read-only User", user.Role);
        Assert.EndsWith("(single sign-on)", user.UserName);
    }

    [Fact]
    public async Task Leaving_every_group_ends_access_at_the_next_sign_in()
    {
        var id = NewId();
        var session = With((await SignedIn(Person(id, "viewers"))).Token);
        var refused = await SignIn(Person(id, "other"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("not in a group", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/auth/me", Ct)).StatusCode);
        // The history shows the groups that arrived, so an administrator can see what to add.
        await using var db = api.Database.Open();
        Assert.Contains("other", (await db.AuditEvents.Where(a => a.Action == "sso_refused").OrderByDescending(a => a.At).FirstAsync(Ct)).ChangesJson);

        var stranger = NewId();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Person(stranger))).StatusCode);
        Assert.False(await db.Users.AnyAsync(u => u.ExternalId == stranger, Ct));
    }

    [Fact]
    public async Task A_department_limit_applies_and_a_deleted_department_refuses()
    {
        await using var db = api.Database.Open();
        var department = new Department(api.Database.OrganisationId, "Sales " + NewId());
        db.Add(department);
        await db.SaveChangesAsync(Ct);
        await SetUp(Group("sales", "Department Manager", department.Id));
        var id = NewId();
        Assert.Equal(department.Id, (await SignedIn(Person(id, "sales"))).User.DepartmentScopeId);
        await db.Users.Where(u => u.ExternalId == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.DepartmentScopeId, (Guid?)null), Ct);
        await db.Departments.Where(d => d.Id == department.Id).ExecuteDeleteAsync(Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(Person(id, "sales"))).StatusCode);
    }

    [Theory]
    [InlineData("nonce", "another sign-in")]
    [InlineData("aud", "another-app")]
    [InlineData("iss", "https://evil.example.com")]
    [InlineData("exp", 1_700_000_000)]
    [InlineData("azp", "another-app")]
    [InlineData("key", "")]
    [InlineData("unsigned", "")]
    public async Task An_answer_that_does_not_check_out_is_refused(string what, object value)
    {
        var claims = Person(NewId(), "managers");
        if (what is not ("key" or "unsigned")) claims[what] = value;
        var forged = what == "key" ? new Microsoft.IdentityModel.Tokens.RsaSecurityKey(System.Security.Cryptography.RSA.Create(2048)) { KeyId = provider.Key.KeyId } : null;
        var response = await Finish(await Return(provider.SignIn(await Start(), claims, forged, what == "unsigned")));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("provider's answer", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Codes_work_once_and_only_for_whoever_started()
    {
        var answer = provider.SignIn(await Start(), Person(NewId(), "viewers"));
        var code = await Return(answer);
        Assert.Equal(HttpStatusCode.BadRequest, (await _browser.GetAsync($"/sign-in/callback?code={answer.Code}&state={answer.State}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Finish(code, SessionToken.Create())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Finish(code)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Finish(code)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _browser.GetAsync("/sign-in/callback?code=x&state=unknown", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_browser_only_returns_to_this_site_the_app_or_this_computer()
    {
        foreach (var bad in new[] { "https://evil.example.com", "//evil.example.com", "80", "99999", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await _browser.GetAsync($"/sign-in/start?return={Uri.EscapeDataString(bad)}&challenge={SessionToken.Hash("x")}", Ct)).StatusCode);
        foreach (var (to, expected) in new[] { ("app", "com.repasscloud.custodia://sign-in?code="), ("50123", "http://127.0.0.1:50123/sign-in?code=") })
        {
            var (code, state) = provider.SignIn(await Start(to), Person(NewId(), "viewers"));
            Assert.StartsWith(expected, (await _browser.GetAsync($"/sign-in/callback?code={code}&state={state}", Ct)).Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task New_signing_keys_and_short_tokens_are_handled()
    {
        await SignedIn(Person(NewId(), "viewers"));
        for (var i = 0; i < 2; i++)
        {
            provider.RotateKey();
            await SignedIn(Person(NewId(), "viewers"));
        }
        var id = NewId();
        provider.UserInfo = new() { ["sub"] = id, ["name"] = "From Okta", ["groups"] = new[] { "viewers" } };
        Assert.Equal("From Okta", (await SignedIn(new() { ["sub"] = id })).User.DisplayName);
        // Someone else's details are ignored.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(new() { ["sub"] = NewId() })).StatusCode);

        var tooMany = new Dictionary<string, object> { ["sub"] = NewId(), ["name"] = "Busy", ["hasgroups"] = true };
        Assert.Contains("too many groups", await (await SignIn(tooMany)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Accounts_from_the_provider_have_no_password_and_cannot_be_the_only_administrator()
    {
        await SetUp(Group("admins", "System Administrator"));
        var id = NewId();
        var user = (await SignedIn(Person(id, "admins"))).User;
        foreach (var password in new[] { "", ApiFixture.Password })
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().PostAsJsonAsync("/api/auth/sign-in", new SignInRequest(user.UserName, password, "Test"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.PostAsJsonAsync($"/api/users/{user.Id}/reset-password", new ResetPasswordRequest("a long new password"), Ct)).StatusCode);

        var users = (await _admin.GetFromJsonAsync<List<UserDto>>("/api/users", Ct))!;
        var mine = users.Single(u => u.Id == user.Id);
        Assert.True(mine.SingleSignOn);
        Assert.Equal(422, await Change(mine, _roles["Read-only User"], true)); // the group decides
        var locals = users.Where(u => u.RoleName == "System Administrator" && !u.SingleSignOn && u.IsActive).ToList();
        var results = new List<int>();
        foreach (var local in locals.OrderBy(u => u.DisplayName)) results.Add(await Change(local, _roles["Read-only User"], true, With((await SignedIn(Person(id, "admins"))).Token)));
        Assert.Equal(422, results[^1]);
        Assert.All(results.SkipLast(1), r => Assert.Equal(200, r));
        await using var db = api.Database.Open();
        await db.Users.Where(u => locals.Select(l => l.Id).Contains(u.Id)).ExecuteUpdateAsync(s => s.SetProperty(u => u.RoleId, _roles["System Administrator"]), Ct);

        Assert.Equal(200, await Change(mine, mine.RoleId, false)); // turned off here, whatever the provider says
        Assert.Contains("turned off", await (await SignIn(Person(id, "admins"))).Content.ReadAsStringAsync(Ct));
    }

    private async Task<int> Change(UserDto user, Guid role, bool active, HttpClient? by = null)
    {
        await using var db = api.Database.Open();
        var version = await db.Users.Where(u => u.Id == user.Id).Select(u => u.Version).SingleAsync(Ct);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/users/{user.Id}") { Content = JsonContent.Create(new UpdateUserRequest(user.DisplayName, role, user.DepartmentScopeId, active)) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        return (int)(await (by ?? _admin).SendAsync(request, Ct)).StatusCode;
    }

    [Fact]
    public async Task Settings_are_checked_and_the_secret_stays_with_its_provider()
    {
        var text = await _admin.GetStringAsync("/api/settings", Ct);
        Assert.DoesNotContain(SignInProvider.Secret, text);
        Assert.Contains($"{Server}/sign-in/callback", text);
        var input = Input(Group("viewers", "Read-only User"));
        Assert.Equal(204, (await Put(input with { Secret = null })).Status);
        Assert.Contains("\"field\":\"Secret\"", (await Put(input with { Secret = null, ClientId = "other" })).Body);
        Assert.Contains("\"field\":\"Authority\"", (await Put(input with { Authority = "http://login.example.com" })).Body);
        Assert.Contains("\"field\":\"PublicUrl\"", (await Put(input with { PublicUrl = "http://assets.example.com" })).Body);
        Assert.Contains("\"field\":\"Groups\"", (await Put(input with { Groups = [new("x", null, Guid.NewGuid(), null)] })).Body);
        Assert.Contains("calls itself", (await Put(input with { Authority = provider.Address.Replace("127.0.0.1", "localhost") })).Body);
        Assert.Equal(403, (await Put(input, await api.As("Asset Administrator"))).Status);

        Assert.Equal(204, (await Put(input with { Enabled = false })).Status);
        Assert.Null((await api.Anonymous().GetFromJsonAsync<SignInOptions>("/api/auth/options", Ct))!.SingleSignOn);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync($"/sign-in/start?return=web&challenge={SessionToken.Hash("x")}", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_real_provider_signs_someone_in()
    {
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0)) { free.Start(); port = ((IPEndPoint)free.LocalEndpoint).Port; }
        var config = $"""
            issuer: http://127.0.0.1:{port}/dex
            storage: {"{"} type: memory {"}"}
            web: {"{"} http: 0.0.0.0:5556 {"}"}
            oauth2: {"{"} skipApprovalScreen: true {"}"}
            staticClients:
              - {"{"} id: custodia, secret: dex-secret, name: Custodia, redirectURIs: ['{Server}/sign-in/callback'] {"}"}
            connectors:
              - {"{"} type: mockCallback, id: mock, name: Mock {"}"}
            """;
        await using var dex = new ContainerBuilder("ghcr.io/dexidp/dex:v2.46.1").WithPortBinding(port, 5556).WithResourceMapping(Encoding.UTF8.GetBytes(config), FilePath.Of("/etc/dex/test.yaml"))
            .WithCommand("dex", "serve", "/etc/dex/test.yaml").WithWaitStrategy(Wait.ForUnixContainer().UntilExternalTcpPortIsAvailable(5556)).Build();
        await dex.StartAsync(Ct);
        var settings = new SsoSettingsInput(true, "Dex", $"http://127.0.0.1:{port}/dex", "custodia", Server, "dex-secret", "openid profile email groups", Groups: [Group("authors", "Asset Manager")]);
        for (var i = 0; ; i++)
        {
            var (status, body) = await Put(settings);
            if (status == 204) break;
            Assert.True(i < 40, body);
            await Task.Delay(250, Ct);
        }
        using var web = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true });
        var at = await Start();
        for (var i = 0; i < 10 && !at.AbsoluteUri.StartsWith(Server + "/sign-in/callback"); i++)
            at = new Uri(at, (await web.GetAsync(at, Ct)).Headers.Location!);
        var response = await Finish((await _browser.GetAsync(at.PathAndQuery, Ct)).Headers.Location!.OriginalString["/#sign-in=".Length..]);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var user = (await response.Content.ReadFromJsonAsync<SignInResponse>(Ct))!.User;
        Assert.Equal(("Asset Manager", "Kilgore Trout"), (user.Role, user.DisplayName));
    }

    [Fact]
    public async Task A_seat_is_needed_just_as_with_a_password()
    {
        api.InstallLicence(1);
        await using (var db = api.Database.Open()) await db.Seats.ExecuteDeleteAsync(Ct);
        var (one, two) = (await SignedIn(Person(NewId(), "viewers")), await SignedIn(Person(NewId(), "viewers")));
        Assert.Equal(HttpStatusCode.OK, (await With(one.Token).GetAsync("/api/assets", Ct)).StatusCode);
        var full = await With(two.Token).GetAsync("/api/assets", Ct);
        Assert.Contains("seats_full", await full.Content.ReadAsStringAsync(Ct));
    }
}
