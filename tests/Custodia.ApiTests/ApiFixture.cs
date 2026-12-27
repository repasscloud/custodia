using System.Net.Http.Headers;
using System.Net.Http.Json;
using Custodia.Contracts;
using Custodia.Domain.Access;
using Custodia.Infrastructure.Access;
using Custodia.Infrastructure.Licensing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>A running API on its own database, shared by the tests in one class.</summary>
public sealed class ApiFixture(DatabaseServer server) : IAsyncLifetime
{
    public const string Password = "correct horse battery";
    // Hashing is deliberately slow, so test users share one hash.
    private static readonly string PasswordHash = PasswordHasher.Hash(Password);
    private WebApplicationFactory<Program> _factory = null!;
    private readonly string _licencePath = Path.Combine(Path.GetTempPath(), $"custodia-{Guid.NewGuid():N}.json");
    public string Reports => Path.Combine(Files, "reports");
    public string Files { get; } = Directory.CreateTempSubdirectory("custodia-files-").FullName;
    /// <summary>Null means unlimited. Set before the fixture starts.</summary>
    public int? Seats { get; init; }
    /// <summary>Extra server settings.</summary>
    public Dictionary<string, string> Settings { get; init; } = [];
    public void InstallLicence(int? seats) => InstallLicenceFile(TestLicences.Create(seats));
    public void InstallLicenceFile(byte[] licence) => File.WriteAllBytes(_licencePath, licence);
    public void RemoveLicence() => File.Delete(_licencePath);
    public TestDatabase Database { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Database = await server.CreateAsync();
        InstallLicence(Seats);
        _factory = Start();
    }

    /// <summary>Stops the server and starts it with other settings on the same database, as an administrator would. Clients must be made again.</summary>
    public async Task RestartAsync(Dictionary<string, string> settings)
    {
        await _factory.DisposeAsync();
        Settings.Clear();
        foreach (var (key, value) in settings) Settings[key] = value;
        _factory = Start();
    }

    private WebApplicationFactory<Program> Start() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Provider", Database.Provider);
            b.UseSetting("Database:ConnectionString", Database.AppConnection);
            b.UseSetting("Sessions:SignInsPerMinute", "10000");
            b.UseSetting("Api:MinimumClientBuild", "3");
            b.UseSetting("Licence:FilePath", _licencePath);
            b.UseSetting("Storage:RootPath", Files);
            b.UseSetting("Reports:RootPath", Reports);
            b.UseSetting("Secrets:KeyPath", Path.Combine(Files, "keys"));
            foreach (var (key, value) in Settings) b.UseSetting(key, value);
            b.ConfigureTestServices(s => s.AddSingleton(new LicenceVerifier([TestLicences.Key])));
        });

    public HttpClient Anonymous(string? version = "2026-12")
    {
        var client = _factory.CreateClient();
        if (version is not null) client.DefaultRequestHeaders.Add("X-API-Version", version);
        return client;
    }

    /// <summary>The server's own services, for commands that have no address.</summary>
    public AsyncServiceScope Scope() => _factory.Services.CreateAsyncScope();

    /// <summary>Like a web browser following links: no version header, and redirects are left for the test to check.</summary>
    public HttpClient Browser() => _factory.CreateClient(new() { AllowAutoRedirect = false });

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

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        RemoveLicence();
        Directory.Delete(Files, recursive: true);
    }
}
