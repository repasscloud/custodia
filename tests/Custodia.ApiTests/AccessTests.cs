using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class AccessTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task AssertError(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private Task<HttpResponseMessage> TrySignIn(string name, string password) =>
        api.Anonymous().PostAsJsonAsync("/api/auth/sign-in", new SignInRequest(name, password, "Test"), Ct);

    [Fact]
    public async Task Signed_in_user_sees_their_role_and_can_sign_out()
    {
        var client = await api.As("Asset Manager");
        var me = await client.GetFromJsonAsync<CurrentUser>("/api/auth/me", Ct);
        Assert.Equal("Asset Manager", me!.Role);
        Assert.Contains("assets.write", me.Permissions);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/sign-out", null, Ct)).StatusCode);
        await AssertError(await client.GetAsync("/api/auth/me", Ct), HttpStatusCode.Unauthorized, "unauthorised");
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_look_the_same()
    {
        var user = await api.AddUser("Standard User");
        var wrong = await TrySignIn(user.UserName, "wrong password!");
        var unknown = await TrySignIn("nobody", "wrong password!");
        await AssertError(wrong, HttpStatusCode.Unauthorized, "sign_in_failed");
        Assert.Equal(await wrong.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_even_for_the_right_one()
    {
        var user = await api.AddUser("Standard User");
        for (var i = 0; i < 5; i++) await TrySignIn(user.UserName, "wrong password!");
        await AssertError(await TrySignIn(user.UserName, ApiFixture.Password), HttpStatusCode.Unauthorized, "sign_in_failed");
    }

    [Fact]
    public async Task Sixth_device_signs_out_the_oldest()
    {
        var user = await api.AddUser("Standard User");
        var first = await api.SignIn(user, "1");
        HttpClient last = first;
        for (var i = 2; i <= 6; i++) last = await api.SignIn(user, $"{i}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/auth/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await last.GetAsync("/api/auth/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Stored_session_never_contains_the_token()
    {
        var client = await api.As("Standard User");
        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;
        await using var db = api.Database.Open();
        Assert.False(await db.UserSessions.AnyAsync(s => s.TokenHash == token, Ct));
    }

    [Fact]
    public async Task Only_user_managers_can_reach_user_administration()
    {
        await AssertError(await (await api.As("Asset Administrator")).GetAsync("/api/users", Ct), HttpStatusCode.Forbidden, "forbidden");
        await AssertError(await api.Anonymous().GetAsync("/api/users", Ct), HttpStatusCode.Unauthorized, "unauthorised");
        Assert.Equal(HttpStatusCode.OK, (await (await api.As("System Administrator")).GetAsync("/api/users", Ct)).StatusCode);
    }

    [Fact]
    public async Task Deactivated_user_is_signed_out_at_once()
    {
        var admin = await api.As("System Administrator");
        var user = await api.AddUser("Standard User");
        var client = await api.SignIn(user);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/users/{user.Id}")
        {
            Content = JsonContent.Create(new UpdateUserRequest("Gone", user.RoleId, null, false)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(request, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Updates_need_a_current_version()
    {
        var admin = await api.As("System Administrator");
        var user = await api.AddUser("Standard User");
        var body = new UpdateUserRequest("New", user.RoleId, null, true);
        await AssertError(await admin.PutAsJsonAsync($"/api/users/{user.Id}", body, Ct), (HttpStatusCode)428, "version_required");
        var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/users/{user.Id}") { Content = JsonContent.Create(body) };
        stale.Headers.TryAddWithoutValidation("If-Match", "\"9\"");
        await AssertError(await admin.SendAsync(stale, Ct), HttpStatusCode.Conflict, "conflict");
    }

    [Fact]
    public async Task Short_password_and_duplicate_name_are_rejected()
    {
        var admin = await api.As("System Administrator");
        var existing = await api.AddUser("Standard User");
        await AssertError(await admin.PostAsJsonAsync("/api/users",
            new CreateUserRequest("shorty", "S", "short", existing.RoleId, null), Ct), HttpStatusCode.UnprocessableEntity, "invalid");
        await AssertError(await admin.PostAsJsonAsync("/api/users",
            new CreateUserRequest(existing.UserName.ToUpperInvariant(), "D", ApiFixture.Password, existing.RoleId, null), Ct),
            HttpStatusCode.Conflict, "duplicate");
    }

    [Fact]
    public async Task Changing_password_signs_out_other_devices_only()
    {
        var user = await api.AddUser("Standard User");
        var here = await api.SignIn(user);
        var elsewhere = await api.SignIn(user);
        Assert.Equal(HttpStatusCode.NoContent, (await here.PostAsJsonAsync("/api/auth/change-password",
            new ChangePasswordRequest(ApiFixture.Password, "a brand new password"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await here.GetAsync("/api/auth/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await elsewhere.GetAsync("/api/auth/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Api_version_and_client_build_are_checked()
    {
        await AssertError(await api.Anonymous(null).GetAsync("/api/auth/me", Ct), HttpStatusCode.BadRequest, "api_version_required");
        await AssertError(await api.Anonymous("2020-01").GetAsync("/api/auth/me", Ct), HttpStatusCode.Conflict, "api_version_unsupported");
        var old = api.Anonymous();
        old.DefaultRequestHeaders.Add("X-Client-Build", "2");
        await AssertError(await old.GetAsync("/api/auth/me", Ct), HttpStatusCode.UpgradeRequired, "client_too_old");
        var capabilities = await api.Anonymous(null).GetFromJsonAsync<Capabilities>("/api/system/capabilities", Ct);
        Assert.Equal((3, "2026-12"), (capabilities!.MinimumClientBuild, capabilities.SupportedApiVersions[^1]));
    }

    [Fact]
    public async Task Unknown_route_is_404_problem_json_when_signed_in()
    {
        var response = await (await api.As("Read-only User")).GetAsync("/api/nope", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Ready_when_migrated()
    {
        Assert.Equal(HttpStatusCode.OK, (await api.Anonymous().GetAsync("/health/ready", Ct)).StatusCode);
    }
}
