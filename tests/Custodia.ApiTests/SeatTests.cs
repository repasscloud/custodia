using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Custodia.Contracts;
using Custodia.Infrastructure.Licensing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Custodia.ApiTests;

public sealed class SeatTests(DatabaseServer server) : IAsyncLifetime
{
    private const int Limit = 5;
    private readonly ApiFixture _api = new(server) { Seats = Limit };
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public ValueTask InitializeAsync() => _api.InitializeAsync();
    public ValueTask DisposeAsync() => _api.DisposeAsync();

    private static Task<HttpResponseMessage> Work(HttpClient client) => client.GetAsync("/api/assets", Ct);

    private static async Task AssertError(HttpResponseMessage response, int status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == (int)response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    private static async Task<bool> Heartbeat(HttpClient client, bool active) =>
        (await (await client.PostAsJsonAsync("/api/session/heartbeat", new HeartbeatRequest(active), Ct)).Content.ReadFromJsonAsync<HeartbeatResponse>(Ct))!.HasSeat;

    private async Task<List<HttpClient>> Fill()
    {
        var clients = new List<HttpClient>();
        for (var i = 0; i < Limit; i++)
        {
            clients.Add(await _api.As("Read-only User"));
            Assert.Equal(HttpStatusCode.OK, (await Work(clients[i])).StatusCode);
        }
        return clients;
    }

    /// <summary>Moves recorded times into the past instead of waiting.</summary>
    private async Task Age(int heartbeatMinutes, int activityMinutes)
    {
        await using var db = _api.Database.Open();
        foreach (var seat in await db.Seats.ToListAsync(Ct))
        {
            seat.LastHeartbeatAt = seat.LastHeartbeatAt.AddMinutes(-heartbeatMinutes);
            seat.LastActivityAt = seat.LastActivityAt.AddMinutes(-activityMinutes);
        }
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Twenty_people_at_once_get_exactly_five_seats()
    {
        var clients = new List<HttpClient>();
        for (var i = 0; i < 20; i++) clients.Add(await _api.As("Read-only User"));
        var results = await Task.WhenAll(clients.Select(Work));
        Assert.Equal(Limit, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(20 - Limit, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task One_person_making_many_first_requests_takes_one_seat()
    {
        var user = await _api.AddUser("Read-only User");
        var (desktop, phone) = (await _api.SignIn(user, "Desktop"), await _api.SignIn(user, "Phone"));
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Work(i % 2 == 0 ? desktop : phone)));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await using var db = _api.Database.Open();
        Assert.Equal(1, await db.Seats.CountAsync(Ct));
    }

    [Fact]
    public async Task Full_server_turns_away_newcomers_but_never_those_working()
    {
        var working = await Fill();
        var late = await _api.As("Read-only User");
        await AssertError(await Work(late), 409, "seats_full");
        Assert.False(await Heartbeat(late, active: true));
        foreach (var client in working) Assert.Equal(HttpStatusCode.OK, (await Work(client)).StatusCode);
    }

    [Fact]
    public async Task Closed_apps_free_their_seats_after_five_minutes()
    {
        await Fill();
        var late = await _api.As("Read-only User");
        await Age(4, 4);
        await AssertError(await Work(late), 409, "seats_full");
        await Age(2, 2);
        Assert.Equal(HttpStatusCode.OK, (await Work(late)).StatusCode);
    }

    [Fact]
    public async Task Idle_app_loses_its_seat_after_thirty_minutes_and_takes_one_again_when_used()
    {
        var client = await _api.As("Read-only User");
        await Work(client);
        await Age(0, 29);
        Assert.True(await Heartbeat(client, active: false));
        await Age(0, 2);
        Assert.False(await Heartbeat(client, active: false));
        Assert.Equal(HttpStatusCode.OK, (await Work(client)).StatusCode);
    }

    [Fact]
    public async Task Signing_out_frees_the_seat_only_on_the_last_device()
    {
        var user = await _api.AddUser("Read-only User");
        var (desktop, phone) = (await _api.SignIn(user, "Desktop"), await _api.SignIn(user, "Phone"));
        await Work(desktop);
        await Work(phone);
        await using var db = _api.Database.Open();
        await desktop.PostAsync("/api/auth/sign-out", null, Ct);
        Assert.Equal(1, await db.Seats.CountAsync(Ct));
        await phone.PostAsync("/api/auth/sign-out", null, Ct);
        Assert.Equal(0, await db.Seats.CountAsync(Ct));
    }

    [Fact]
    public async Task Administrator_gets_in_when_full_and_can_release_a_seat()
    {
        await Fill();
        var admin = await _api.As("System Administrator");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/users", Ct)).StatusCode);
        await AssertError(await Work(admin), 409, "seats_full");
        var seats = await admin.GetFromJsonAsync<List<SeatDto>>("/api/seats", Ct);
        Assert.Equal(Limit, seats!.Count);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/seats/{seats[0].UserId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Work(admin)).StatusCode);
    }

    [Fact]
    public async Task Without_a_licence_only_administration_works_and_installing_one_needs_no_restart()
    {
        var admin = await _api.As("System Administrator");
        _api.RemoveLicence();
        await AssertError(await Work(admin), 402, "licence_required");
        Assert.Equal("No licence is installed.", (await admin.GetFromJsonAsync<LicenceDto>("/api/licence", Ct))!.Problem);
        _api.InstallLicence(10);
        Assert.Equal(HttpStatusCode.OK, (await Work(admin)).StatusCode);
        Assert.Equal((true, 10, 1), await Describe());

        async Task<(bool, int?, int)> Describe()
        {
            var licence = await admin.GetFromJsonAsync<LicenceDto>("/api/licence", Ct);
            return (licence!.IsValid, licence.MaxConcurrentUsers, licence.SeatsInUse);
        }
    }

    [Fact]
    public async Task Replacing_the_licence_raises_the_limit_without_a_restart()
    {
        var working = await Fill();
        var sixth = await _api.As("Read-only User");
        await AssertError(await Work(sixth), 409, "seats_full");
        _api.InstallLicence(Limit + 1);
        Assert.Equal(HttpStatusCode.OK, (await Work(sixth)).StatusCode);
        foreach (var client in working) Assert.Equal(HttpStatusCode.OK, (await Work(client)).StatusCode);
        await AssertError(await Work(await _api.As("Read-only User")), 409, "seats_full");
    }

    [Fact]
    public async Task Ended_trial_stops_asset_work_but_keeps_administration_and_data()
    {
        var admin = await _api.As("System Administrator");
        var category = await Created<NodeDto>("/api/categories", new NodeInput("Laptop", null));
        var available = (await admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.Single(s => s.Name == "Available").Id;
        var asset = await Created<RecordVersion>("/api/assets", new AssetInput("LT-1", "Laptop", category.Id, available));

        var trial = TestLicences.Claims(Limit);
        (trial["edition"], trial["perpetual"], trial["expiresAt"]) = ("trial", false, DateTimeOffset.UtcNow.AddMinutes(-1));
        _api.InstallLicenceFile(TestLicences.Sign(JsonSerializer.Serialize(trial)));

        await AssertError(await Work(admin), 402, "licence_required");
        var signedInAfter = await _api.As("System Administrator");
        Assert.Equal(HttpStatusCode.OK, (await signedInAfter.GetAsync("/api/users", Ct)).StatusCode);
        Assert.Contains("expired", (await signedInAfter.GetFromJsonAsync<LicenceDto>("/api/licence", Ct))!.Problem);

        _api.InstallLicence(Limit);
        Assert.Equal("LT-1", (await admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{asset.Id}", Ct))!.Summary.Tag);

        async Task<T> Created<T>(string url, object body)
        {
            var response = await admin.PostAsJsonAsync(url, body, Ct);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    }

    [Fact]
    public async Task Enterprise_admits_more_than_a_hundred_people()
    {
        _api.InstallLicence(null);
        await using var scope = _api.Scope();
        var claims = scope.ServiceProvider.GetRequiredService<LicenceProvider>().Current.Claims!;
        Assert.Equal("enterprise", claims.Edition);
        // Straight to the seat service: a hundred password sign-ins would be slow and add nothing.
        var seats = scope.ServiceProvider.GetRequiredService<SeatService>();
        for (var i = 0; i < 101; i++)
        {
            var user = await _api.AddUser("Read-only User");
            Assert.Equal(SeatResult.Held, await seats.UseAsync(user.OrganisationId, user.Id, claims.MaxConcurrentUsers, Ct));
        }
        Assert.Equal(101, (await seats.ListAsync(Ct)).Count);
    }
}
