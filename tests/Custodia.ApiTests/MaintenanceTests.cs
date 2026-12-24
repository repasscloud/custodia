using System.Net;
using System.Net.Http.Json;
using System.Text;
using Custodia.Contracts;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Persistence;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Reminders;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Custodia.ApiTests;

public sealed class MaintenanceTests(ApiFixture api) : IClassFixture<ApiFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private HttpClient _admin = null!;
    private Guid _category;
    private Dictionary<string, Guid> _statuses = null!;

    public async ValueTask InitializeAsync()
    {
        _admin = await api.As("System Administrator");
        _statuses = (await _admin.GetFromJsonAsync<List<StatusDto>>("/api/statuses", Ct))!.ToDictionary(s => s.Name, s => s.Id);
        _category = await Node("categories");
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
    private async Task<Guid> Asset(string status = "Available", Guid? department = null, DateOnly? warranty = null) => (await Read<RecordVersion>(await _admin.PostAsJsonAsync("/api/assets",
        new AssetInput("M" + Guid.NewGuid().ToString("N")[..10], "Ladder", _category, _statuses[status], DepartmentId: department, WarrantyExpiry: warranty), Ct))).Id;
    private async Task<string> Status(Guid id) => (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{id}", Ct))!.Summary.Status;
    private async Task<MaintenancePlanDto> Plan(Guid asset, int dueIn, int? months = 6) =>
        await Read<MaintenancePlanDto>(await _admin.PostAsJsonAsync($"/api/assets/{asset}/maintenance-plans", new MaintenancePlanInput("Inspection", "Safety check", Today.AddDays(dueIn), months), Ct));
    private async Task<MaintenanceJobDto> Open(OpenJobRequest request) => await Read<MaintenanceJobDto>(await _admin.PostAsJsonAsync("/api/maintenance/jobs", request, Ct));

    private async Task<HttpResponseMessage> Close(MaintenanceJobDto job, object? body, int? version = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/maintenance/jobs/{job.Id}/{(body is null ? "cancel" : "complete")}") { Content = JsonContent.Create(body ?? new { }) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version ?? job.Version}\"");
        return await _admin.SendAsync(request, Ct);
    }

    private async Task<MaintenancePlanDto> Plan(Guid asset) => (await _admin.GetFromJsonAsync<Page<MaintenancePlanDto>>($"/api/maintenance/plans?assetId={asset}&includeInactive=true", Ct))!.Items.Single();

    [Fact]
    public async Task Plans_and_work_are_searched_filtered_and_sorted()
    {
        var key = "W" + Guid.NewGuid().ToString("N")[..6];
        Guid mine = await Node("departments"), other = await Node("suppliers");
        var acme = (await Read<NodeDto>(await _admin.PostAsJsonAsync("/api/suppliers", new NodeInput($"{key} Acme"), Ct))).Id;
        Guid a = await Asset(department: mine), b = await Asset();
        async Task<MaintenancePlanDto> Add(Guid asset, string name, string kind, int due, Guid supplier) => await Read<MaintenancePlanDto>(await _admin.PostAsJsonAsync(
            $"/api/assets/{asset}/maintenance-plans", new MaintenancePlanInput(kind, $"{key} {name}", Today.AddDays(due), 6, supplier), Ct));
        var late = await Add(a, "late", "Service", -2, acme);
        await Add(b, "soon", "Inspection", 5, other);
        await Open(new(a, Kind: "Repair", Title: $"{key} cracked", SupplierId: acme));
        var gone = await Open(new(b, Kind: "Repair", Title: $"{key} wobbly", SupplierId: other));
        await Read<MaintenanceJobDto>(await Close(gone, null));

        async Task<string> Plans(string query, HttpClient? client = null) => string.Join(",",
            (await (client ?? _admin).GetFromJsonAsync<Page<MaintenancePlanDto>>($"/api/maintenance/plans?search={key}&{query}", Ct))!.Items.Select(p => p.Name[(key.Length + 1)..]));
        async Task<string> Jobs(string query, HttpClient? client = null) => string.Join(",",
            (await (client ?? _admin).GetFromJsonAsync<Page<MaintenanceJobDto>>($"/api/maintenance/jobs?search={key}&{query}", Ct))!.Items.Select(j => j.Title[(key.Length + 1)..]));
        Assert.Equal("late,soon", await Plans(""));
        Assert.Equal("soon,late", await Plans("sort=name&descending=true"));
        foreach (var query in new[] { "overdue=true", "kind=Service", $"supplierId={acme}" }) Assert.Equal("late", await Plans(query));
        Assert.Equal("cracked,wobbly", await Jobs("sort=title&descending=false"));
        Assert.Equal("wobbly", await Jobs("status=Cancelled"));
        Assert.Equal("cracked", await Jobs($"supplierId={acme}"));
        Assert.Equal("late", string.Join(",", (await _admin.GetFromJsonAsync<Page<MaintenancePlanDto>>($"/api/maintenance/plans?search={key}%20acme", Ct))!.Items.Select(p => p.Name[(key.Length + 1)..])));
        await Refused(await _admin.GetAsync("/api/maintenance/jobs?sort=nope", Ct), "cannot be sorted");

        var manager = await api.As("Department Manager", mine);
        Assert.Equal(("late", "cracked"), (await Plans("", manager), await Jobs("", manager)));
        Assert.Equal(late.Id, (await manager.GetFromJsonAsync<MaintenancePlanDto>($"/api/maintenance/plans/{late.Id}", Ct))!.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/maintenance/jobs/{gone.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Finished_work_sets_the_next_due_date()
    {
        var asset = await Asset();
        var plan = await Plan(asset, -3);
        Assert.True(plan.IsOverdue);
        var job = await Open(new(asset, plan.Id));
        Assert.Equal(("Inspection", "Safety check"), (job.Kind, job.Title));
        await Refused(await _admin.PostAsJsonAsync("/api/maintenance/jobs", new OpenJobRequest(asset, plan.Id), Ct), "already has an open job");
        await Refused(await Close(job, new CompleteJobRequest(Today.AddDays(1))), "future");
        await Refused(await Close(job, new CompleteJobRequest(Today, Cost: 10)), "Currency");
        await Refused(await Close(job, new CompleteJobRequest(Today), version: 9), "conflict", 409);
        var done = await Read<MaintenanceJobDto>(await Close(job, new CompleteJobRequest(Today.AddDays(-1), Cost: 120.5m, Currency: "aud", Reference: "INV-1")));
        Assert.Equal(("Completed", 120.5m, "AUD", "Passed"), (done.Status, done.Cost, done.Currency, done.Outcome));
        Assert.Equal(Today.AddDays(-1).AddMonths(6), (await Plan(asset)).NextDue);
        await Refused(await Close(done, new CompleteJobRequest(Today)), "already closed");

        // A certificate's own expiry wins over the interval, and failed work stays due.
        await Read<MaintenanceJobDto>(await Close(await Open(new(asset, plan.Id)), new CompleteJobRequest(Today, ValidUntil: Today.AddDays(100))));
        await Read<MaintenanceJobDto>(await Close(await Open(new(asset, plan.Id)), new CompleteJobRequest(Today, "Failed")));
        Assert.Equal(Today.AddDays(100), (await Plan(asset)).NextDue);
    }

    [Fact]
    public async Task One_off_work_stops_after_it_is_done()
    {
        var asset = await Asset();
        var plan = await Plan(asset, 5, months: null);
        await Read<MaintenanceJobDto>(await Close(await Open(new(asset, plan.Id)), new CompleteJobRequest(Today)));
        Assert.False((await Plan(asset)).IsActive);
    }

    [Fact]
    public async Task Out_of_service_jobs_put_the_asset_back_only_when_it_is_right_to()
    {
        var asset = await Asset();
        MaintenanceJobDto first = await Open(new(asset, Kind: "Repair", Title: "Rung", OutOfService: true)), second = await Open(new(asset, Kind: "Repair", Title: "Paint", OutOfService: true));
        Assert.Equal("Under maintenance", await Status(asset));
        await Read<MaintenanceJobDto>(await Close(first, new CompleteJobRequest(Today)));
        Assert.Equal("Under maintenance", await Status(asset)); // the second job still needs it
        await Read<MaintenanceJobDto>(await Close(second, null));
        Assert.Equal("Available", await Status(asset));

        await Read<MaintenanceJobDto>(await Close(await Open(new(asset, Kind: "Repair", Title: "Weld", OutOfService: true)), new CompleteJobRequest(Today, "Failed")));
        Assert.Equal("Under maintenance", await Status(asset));

        var lost = await Asset();
        var job = await Open(new(lost, Kind: "Repair", Title: "Fix", OutOfService: true));
        var version = (await _admin.GetFromJsonAsync<AssetDetail>($"/api/assets/{lost}", Ct))!.Summary.Version;
        await Read<object>(await _admin.PostAsJsonAsync("/api/assets/bulk", new BulkEditRequest([new(lost, version)], StatusId: _statuses["Missing"]), Ct));
        await Read<MaintenanceJobDto>(await Close(job, new CompleteJobRequest(Today)));
        Assert.Equal("Missing", await Status(lost));
    }

    [Fact]
    public async Task Reminders_cover_every_kind_and_respect_departments()
    {
        var mine = await Node("departments");
        Guid asset = await Asset(department: mine, warranty: Today.AddDays(12)), other = await Asset(warranty: Today.AddDays(10));
        await Plan(asset, -1);
        var person = await Read<PersonDto>(await _admin.PostAsJsonAsync("/api/people", new PersonInput("Lee", DepartmentId: mine), Ct));
        await Read<LoanDto>(await _admin.PostAsJsonAsync("/api/loans", new LoanInput(asset, person.Id, Today.AddDays(5), LendNow: true), Ct));
        await Read<ChecklistDto>(await _admin.PostAsJsonAsync("/api/checklists", new ChecklistInput("Return", person.Id, Due: Today.AddDays(6)), Ct));
        var manager = await api.As("Department Manager", mine);
        var due = await manager.GetFromJsonAsync<List<ReminderDto>>("/api/reminders?days=30", Ct);
        Assert.Equal(["Maintenance", "Loan", "Checklist", "Warranty"], due!.Select(d => d.Type));
        Assert.Equal([true, false, false, false], due!.Select(d => d.IsOverdue));
        Assert.Equal(2, (await manager.GetFromJsonAsync<List<ReminderDto>>("/api/reminders?days=5", Ct))!.Count);
        Assert.Contains((await _admin.GetFromJsonAsync<List<ReminderDto>>("/api/reminders", Ct))!, d => d.AssetId == other);

        // Someone inactive who still holds an asset comes before anything overdue.
        await using (var db = api.Database.Open())
        {
            (await db.People.SingleAsync(p => p.Id == person.Id, Ct)).IsActive = false;
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(["Leaver", "Maintenance"], (await manager.GetFromJsonAsync<List<ReminderDto>>("/api/reminders?days=30", Ct))!.Take(2).Select(d => d.Type));
        Assert.DoesNotContain((await (await api.As("Department Manager", await Node("departments"))).GetFromJsonAsync<List<ReminderDto>>("/api/reminders?days=30", Ct))!, d => d.Type == "Leaver");
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync("/api/maintenance/jobs", new OpenJobRequest(asset, Kind: "Repair", Title: "X"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.As("Maintenance Officer", mine)).PostAsJsonAsync("/api/maintenance/jobs", new OpenJobRequest(other, Kind: "Repair", Title: "X"), Ct)).StatusCode);
    }

    private sealed class Outbox : IEmailSender
    {
        public List<string> Sent { get; } = [];
        public Exception? Broken { get; set; }
        public async Task<string?> SendAsync(EmailSettings settings, EmailMessage message, CancellationToken ct)
        {
            await Task.Delay(100, ct);
            lock (Sent) Sent.Add(message.Subject + "\n" + message.Text);
            if (Broken is not null) throw Broken;
            return null;
        }
    }

    [Fact]
    public async Task Daily_email_is_sent_once_even_with_several_servers_and_retried_after_a_failure()
    {
        await Plan(await Asset(), -2);
        var outbox = new Outbox();
        Task<bool> Server() => Digest(outbox, TimeProvider.System);
        foreach (var failure in new[] { Failure.Temporary, Failure.Refused })
        {
            outbox.Broken = new IntegrationException("not sent", null, failure);
            await Assert.ThrowsAsync<IntegrationException>(Server);
        }
        outbox.Broken = null;
        outbox.Sent.Clear();
        Assert.Equal(1, (await Task.WhenAll(Server(), Server(), Server())).Count(sent => sent));
        Assert.False(await Server());
        Assert.Contains("OVERDUE", Assert.Single(outbox.Sent));
    }

    private async Task<bool> Digest(Outbox outbox, TimeProvider clock)
    {
        await using var db = api.Database.Open();
        var calendar = new OrganisationCalendar(clock, TimeZoneInfo.Utc);
        return await new ReminderDigest(db, new ReminderService(db, calendar), calendar, outbox, clock).SendAsync(
            new EmailSettings { Method = EmailMethod.Smtp, From = "a@example.com", To = "b@example.com" }, Ct);
    }

    private sealed class On(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    [Fact]
    public async Task Daily_email_that_may_have_been_sent_is_never_sent_again_that_day()
    {
        await Plan(await Asset(), -2);
        var day = 0;
        foreach (var failure in new Exception[] { new IntegrationException("no answer", null, Failure.Unknown), new InvalidOperationException("a mistake nobody expected") })
        {
            // Days of its own, so that other tests in this database are not in the way.
            var clock = new On(DateTimeOffset.UtcNow.AddDays(400 + day++));
            var outbox = new Outbox { Broken = failure };
            await Assert.ThrowsAsync(failure.GetType(), () => Digest(outbox, clock));
            outbox.Broken = null;
            Assert.False(await Digest(outbox, clock));
            Assert.Single(outbox.Sent);
        }
    }

    [Fact]
    public void Reminders_wait_longer_each_time_and_then_give_up_until_something_changes()
    {
        var (retries, day, settings, now) = (new ReminderRetries(), new DateOnly(2026, 12, 24), new EmailSettings { Host = "a" }, DateTimeOffset.UnixEpoch);
        void Fail(Failure failure, TimeSpan? asked = null) => retries.Failed(new IntegrationException("x", null, failure, asked), now);
        bool May() => retries.MayTry(day, settings with { }, now);
        foreach (var minutes in new[] { 10, 20, 40, 80, 160 })
        {
            Assert.True(May());
            Fail(Failure.Temporary);
            now += TimeSpan.FromMinutes(minutes - 1);
            Assert.False(May());
            now += TimeSpan.FromMinutes(1);
        }
        Assert.True(May());
        Fail(Failure.Temporary);
        now += TimeSpan.FromHours(10);
        Assert.False(May());
        day = day.AddDays(1);
        Assert.True(May());

        Fail(Failure.Temporary, TimeSpan.FromHours(3)); // as long as the service asked
        now += TimeSpan.FromHours(2);
        Assert.False(May());
        now += TimeSpan.FromHours(1);
        Assert.True(May());
        Fail(Failure.Temporary, TimeSpan.FromHours(30));
        // Neither a new day nor another hour for reminders shortens what the service asked for.
        (day, settings) = (day.AddDays(1), settings with { Hour = 5 });
        Assert.False(May());
        now += TimeSpan.FromHours(29);
        Assert.False(May());
        now += TimeSpan.FromHours(1);
        Assert.True(May());
        Fail(Failure.Temporary, TimeSpan.MaxValue);
        Assert.False(May());

        settings = settings with { Host = "b" }; // another service, which asked for nothing
        Assert.True(May());
        Fail(Failure.Refused);
        now += TimeSpan.FromHours(10);
        Assert.False(May());
    }

    [Fact]
    public async Task Email_reaches_a_real_mail_connection()
    {
        using var server = new MailServer();
        var settings = new EmailSettings { Method = EmailMethod.Smtp, Host = "127.0.0.1", Port = server.Port, Security = SecureSocketOptions.None, From = "custodia@example.com" };
        await new EmailSender(null!, null!).SendAsync(settings, new("a@example.com, b@example.com", "Subject here", "Body here"), Ct);
        var text = await server.Received;
        Assert.All(new[] { "Subject here", "Body here", "RCPT TO:<a@example.com>", "RCPT TO:<b@example.com>" }, part => Assert.Contains(part, text));
    }
}
