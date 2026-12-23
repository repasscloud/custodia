using System.Net.Http.Headers;
using System.Net.Http.Json;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Infrastructure.Access;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>A running API on its own database, shared by the tests in one class.</summary>
public sealed class ApiFixture(DatabaseServer server) : IAsyncLifetime
{
    public const string Password = "correct horse battery";
    // Hashing is deliberately slow, so test users share one hash.
    private static readonly string PasswordHash = PasswordHasher.Hash(Password);
    private WebApplicationFactory<Program> _factory = null!;
    public TestDatabase Database { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Database = await server.CreateAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Provider", Database.Provider);
            b.UseSetting("Database:ConnectionString", Database.Connection);
            b.UseSetting("Sessions:SignInsPerMinute", "10000");
            b.UseSetting("Api:MinimumClientBuild", "3");
        });
    }

    public HttpClient Anonymous(string? version = "2026-12")
    {
        var client = _factory.CreateClient();
        if (version is not null) client.DefaultRequestHeaders.Add("X-API-Version", version);
        return client;
    }

    public async Task<User> AddUser(string role, Guid? departmentScope = null)
    {
        await using var db = Database.Open();
        var roleId = (await db.Roles.SingleAsync(r => r.Name == role)).Id;
        var user = new User(Database.OrganisationId, "u" + Guid.NewGuid().ToString("N"), role, PasswordHash)
        {
            RoleId = roleId, DepartmentScopeId = departmentScope,
        };
        db.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public async Task<HttpClient> SignIn(User user, string device = "Test")
    {
        var client = Anonymous();
        var response = await client.PostAsJsonAsync("/api/auth/sign-in", new SignInRequest(user.UserName, Password, device));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<SignInResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.Token);
        return client;
    }

    public async Task<HttpClient> As(string role, Guid? departmentScope = null) => await SignIn(await AddUser(role, departmentScope));

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();
}
