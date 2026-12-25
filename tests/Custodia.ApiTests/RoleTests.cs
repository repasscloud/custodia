using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Domain.Organisation;
using Custodia.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class RoleTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Name(string start) => $"{start} {Guid.NewGuid():N}";

    private static async Task AssertError(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, int version, object? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return client.SendAsync(request, Ct);
    }

    private static async Task<RoleDto> Add(HttpClient client, string name, params string[] permissions)
    {
        var response = await client.PostAsJsonAsync("/api/roles", new RoleInput(name, permissions), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RoleDto>(Ct))!;
    }

    private async Task<RoleDto> BuiltIn(string name) =>
        (await (await api.As("System Administrator")).GetFromJsonAsync<List<RoleDto>>("/api/roles", Ct))!.Single(r => r.Name == name);

    /// <summary>Someone who manages users but is not an administrator.</summary>
    private async Task<(HttpClient Client, User User, RoleDto Role)> UserManager(Guid? department = null)
    {
        var role = await Add(await api.As("System Administrator"), Name("Help desk"), Permissions.AssetsRead, Permissions.StructureRead, Permissions.UsersManage);
        var user = await api.AddUser(role.Name, department);
        return (await api.SignIn(user), user, role);
    }

    [Fact]
    public async Task A_custom_role_can_be_added_changed_and_deleted_and_works_at_once()
    {
        var admin = await api.As("System Administrator");
        var role = await Add(admin, Name("Auditor"), Permissions.AssetsRead);
        Assert.False(role.IsBuiltIn);
        var user = await api.AddUser(role.Name);
        var client = await api.SignIn(user);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/assets", Ct)).StatusCode);
        await AssertError(await client.GetAsync("/api/users", Ct), HttpStatusCode.Forbidden, "forbidden");

        var changed = await Send(admin, HttpMethod.Put, $"/api/roles/{role.Id}", role.Version, new RoleInput(role.Name, [Permissions.UsersManage]));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users", Ct)).StatusCode);
        await AssertError(await client.GetAsync("/api/assets", Ct), HttpStatusCode.Forbidden, "forbidden");

        var now = (await changed.Content.ReadFromJsonAsync<RoleDto>(Ct))!;
        await AssertError(await Send(admin, HttpMethod.Delete, $"/api/roles/{role.Id}", role.Version), HttpStatusCode.Conflict, "conflict");
        await AssertError(await Send(admin, HttpMethod.Delete, $"/api/roles/{role.Id}", now.Version), HttpStatusCode.Conflict, "in_use");
        await using var db = api.Database.Open();
        await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.RoleId, db.Roles.Single(r => r.Name == "Read-only User").Id), Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(admin, HttpMethod.Delete, $"/api/roles/{role.Id}", now.Version)).StatusCode);

        var history = await db.AuditEvents.Where(a => a.RecordId == role.Id).OrderBy(a => a.At).ToListAsync(Ct);
        Assert.Equal(3, history.Count);
        Assert.Contains(history, h => h.ChangesJson!.Contains("users.manage"));
    }

    [Fact]
    public async Task Bad_roles_are_refused()
    {
        var admin = await api.As("System Administrator");
        var role = await Add(admin, Name("Clerk"), Permissions.AssetsRead);
        await AssertError(await admin.PostAsJsonAsync("/api/roles", new RoleInput(role.Name.ToUpperInvariant(), [Permissions.AssetsRead]), Ct), HttpStatusCode.Conflict, "duplicate");
        await AssertError(await admin.PostAsJsonAsync("/api/roles", new RoleInput(Name("Empty"), []), Ct), HttpStatusCode.UnprocessableEntity, "invalid");
        await AssertError(await admin.PostAsJsonAsync("/api/roles", new RoleInput(Name("Odd"), ["assets.fly"]), Ct), HttpStatusCode.UnprocessableEntity, "invalid");
        await AssertError(await admin.PostAsJsonAsync("/api/roles", new RoleInput(" ", [Permissions.AssetsRead]), Ct), HttpStatusCode.UnprocessableEntity, "invalid");
        var viewer = await BuiltIn("Read-only User");
        await AssertError(await Send(admin, HttpMethod.Put, $"/api/roles/{viewer.Id}", viewer.Version, new RoleInput("Mine", [Permissions.AssetsRead])), HttpStatusCode.UnprocessableEntity, "invalid");
        await AssertError(await Send(admin, HttpMethod.Delete, $"/api/roles/{viewer.Id}", viewer.Version), HttpStatusCode.UnprocessableEntity, "invalid");
        await AssertError(await (await api.As("Asset Administrator")).PostAsJsonAsync("/api/roles", new RoleInput(Name("No"), [Permissions.AssetsRead]), Ct), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Nobody_can_give_a_role_more_than_they_have()
    {
        var admin = await api.As("System Administrator");
        var (client, user, own) = await UserManager();
        await AssertError(await client.PostAsJsonAsync("/api/roles", new RoleInput(Name("Boss"), [Permissions.SystemManage]), Ct), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await Send(client, HttpMethod.Put, $"/api/roles/{own.Id}", own.Version, new RoleInput(own.Name, [.. own.Permissions, Permissions.SystemManage])),
            HttpStatusCode.Forbidden, "exceeds_own_rights");
        var stronger = await Add(admin, Name("Writer"), Permissions.AssetsWrite);
        await AssertError(await Send(client, HttpMethod.Put, $"/api/roles/{stronger.Id}", stronger.Version, new RoleInput(stronger.Name, [Permissions.AssetsRead])), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await Send(client, HttpMethod.Delete, $"/api/roles/{stronger.Id}", stronger.Version), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await Add(client, Name("Weaker"), Permissions.AssetsRead);

        // Nor reach it through users: a new one, themselves, or the password of someone stronger.
        var top = await BuiltIn(DefaultRoles.SystemAdministrator);
        await AssertError(await client.PostAsJsonAsync("/api/users", new CreateUserRequest(Name("x"), "X", ApiFixture.Password, top.Id, null), Ct), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await Send(client, HttpMethod.Put, $"/api/users/{user.Id}", 1, new UpdateUserRequest("Me", top.Id, null, true)), HttpStatusCode.Forbidden, "exceeds_own_rights");
        var boss = await api.AddUser(DefaultRoles.SystemAdministrator);
        await AssertError(await client.PostAsJsonAsync($"/api/users/{boss.Id}/reset-password", new ResetPasswordRequest("a brand new password"), Ct), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await Send(client, HttpMethod.Put, $"/api/users/{boss.Id}", 1, new UpdateUserRequest("Out", own.Id, null, false)), HttpStatusCode.Forbidden, "exceeds_own_rights");
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/users", new CreateUserRequest(Name("y"), "Y", ApiFixture.Password, own.Id, null), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_user_manager_limited_to_a_department_stays_inside_it()
    {
        Guid mine, inside, other;
        await using (var db = api.Database.Open())
        {
            var (a, b) = (new Department(api.Database.OrganisationId, Name("Mine"), null), new Department(api.Database.OrganisationId, Name("Other"), null));
            var c = new Department(api.Database.OrganisationId, Name("Inside"), a.Id);
            db.AddRange(a, b, c);
            await db.SaveChangesAsync(Ct);
            (mine, inside, other) = (a.Id, c.Id, b.Id);
        }
        var (client, user, own) = await UserManager(mine);
        Task<HttpResponseMessage> Create(Guid? department) => client.PostAsJsonAsync("/api/users", new CreateUserRequest(Name("z"), "Z", ApiFixture.Password, own.Id, department), Ct);
        Assert.Equal(HttpStatusCode.Created, (await Create(mine)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Create(inside)).StatusCode);
        await AssertError(await Create(other), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await Create(null), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await Send(client, HttpMethod.Put, $"/api/users/{user.Id}", 1, new UpdateUserRequest("Me", own.Id, null, true)), HttpStatusCode.Forbidden, "exceeds_own_rights");
        await AssertError(await client.PostAsJsonAsync("/api/roles", new RoleInput(Name("All"), [Permissions.AssetsRead]), Ct), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Sign_in_groups_cannot_give_more_than_the_administrator_has()
    {
        var admin = await api.As("System Administrator");
        var role = await Add(admin, Name("Server manager"), Permissions.UsersManage, Permissions.SystemManage);
        var client = await api.As(role.Name);
        SsoSettingsInput Input(Guid roleId) => new(false, "Work", "https://sso.example.com", "custodia", "https://custodia.example.com", "secret", Groups: [new("staff", null, roleId, null)]);
        var version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
        // Other tests here save groups too, and tests run in any order. One that gives more than this person has would rightly stop them.
        (await Send(admin, HttpMethod.Put, "/api/settings/sso", version, Input(role.Id) with { Groups = [] })).EnsureSuccessStatusCode();
        version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
        await AssertError(await Send(client, HttpMethod.Put, "/api/settings/sso", version, Input((await BuiltIn(DefaultRoles.SystemAdministrator)).Id)), HttpStatusCode.Forbidden, "exceeds_own_rights");
        var saved = await Send(client, HttpMethod.Put, "/api/settings/sso", version, Input(role.Id));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Ct));

        // Nor take away a group that gives more than they have: its members would be downgraded, or refused, at their next sign-in.
        version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
        (await Send(admin, HttpMethod.Put, "/api/settings/sso", version, Input((await BuiltIn(DefaultRoles.SystemAdministrator)).Id))).EnsureSuccessStatusCode();
        version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
        await AssertError(await Send(client, HttpMethod.Put, "/api/settings/sso", version, Input(role.Id)), HttpStatusCode.Forbidden, "exceeds_own_rights");

        // A role that a group gives cannot disappear, even with no users.
        var unused = await Add(admin, Name("From a group"), Permissions.AssetsRead);
        version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
        (await Send(admin, HttpMethod.Put, "/api/settings/sso", version, Input(unused.Id))).EnsureSuccessStatusCode();
        await AssertError(await Send(admin, HttpMethod.Delete, $"/api/roles/{unused.Id}", unused.Version), HttpStatusCode.Conflict, "in_use");
    }

    [Fact]
    public async Task A_group_never_ends_up_with_a_role_that_was_deleted_at_the_same_moment()
    {
        var admin = await api.As("System Administrator");
        for (var round = 0; round < 8; round++)
        {
            var role = await Add(admin, Name("Racing"), Permissions.AssetsRead);
            var version = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Version;
            var save = Send(admin, HttpMethod.Put, "/api/settings/sso", version, new SsoSettingsInput(false, "Work", "https://sso.example.com", "custodia", "https://custodia.example.com", "secret",
                Groups: [new("staff", null, role.Id, null)]));
            var delete = Send(admin, HttpMethod.Delete, $"/api/roles/{role.Id}", role.Version);
            foreach (var reply in await Task.WhenAll(save, delete)) Assert.True((int)reply.StatusCode < 500, await reply.Content.ReadAsStringAsync(Ct));
            var groups = (await admin.GetFromJsonAsync<ServerSettingsDto>("/api/settings", Ct))!.SingleSignOn.Groups;
            var roles = (await admin.GetFromJsonAsync<List<RoleDto>>("/api/roles", Ct))!;
            Assert.All(groups, g => Assert.Contains(roles, r => r.Id == g.RoleId));
        }
    }

    [Fact]
    public async Task An_upgrade_gives_system_administrators_new_permissions()
    {
        await using var db = api.Database.Open();
        var before = await db.Roles.SingleAsync(r => r.Name == DefaultRoles.SystemAdministrator, Ct);
        before.SetPermissions(Permissions.All.Except([Permissions.FieldsWrite]));
        await db.SaveChangesAsync(Ct);
        await Seeder.SeedAsync(db, "Ignored", Ct);
        Assert.Contains(Permissions.FieldsWrite, (await BuiltIn(DefaultRoles.SystemAdministrator)).Permissions);
    }
}

/// <summary>Alone on its server, because it needs to know every administrator.</summary>
public sealed class LastAdministratorTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Someone_always_holds_every_right()
    {
        var user = await api.AddUser(DefaultRoles.SystemAdministrator);
        var admin = await api.SignIn(user);
        // Able to manage users is not enough: nobody could ever give the other rights again.
        var role = (await (await admin.PostAsJsonAsync("/api/roles", new RoleInput("Users only", [Permissions.UsersManage]), Ct)).Content.ReadFromJsonAsync<RoleDto>(Ct))!;
        await api.AddUser(role.Name);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/users/{user.Id}") { Content = JsonContent.Create(new UpdateUserRequest("Me", role.Id, null, true)) };
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        var response = await admin.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("System Administrator", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(DefaultRoles.SystemAdministrator, (await admin.GetFromJsonAsync<CurrentUser>("/api/auth/me", Ct))!.Role);
    }
}
