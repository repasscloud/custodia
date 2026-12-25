using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Custodia.Contracts;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Microsoft365;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Custodia.ApiTests;

public sealed class SettingsTests(ApiFixture api, S3Server s3) : IClassFixture<ApiFixture>, IClassFixture<S3Server>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Password = "a-very-secret-password";
    private HttpClient _admin = null!;

    public async ValueTask InitializeAsync()
    {
        await Restart([]);
        await using var db = api.Database.Open();
        await db.ServerSettings.ExecuteDeleteAsync(Ct);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task Restart(Dictionary<string, string> settings)
    {
        await api.RestartAsync(settings);
        _admin = await api.As("System Administrator");
    }

    private async Task<ServerSettingsDto> Get()
    {
        var text = await _admin.GetStringAsync("/api/settings", Ct);
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain(S3Server.Secret, text);
        return JsonSerializer.Deserialize<ServerSettingsDto>(text, JsonSerializerOptions.Web)!;
    }

    private async Task<(int Status, string Body)> Put(string what, object input, int version)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/settings/{what}") { Content = JsonContent.Create(input) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        var response = await _admin.SendAsync(request, Ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static readonly EmailSettingsInput Mailgun = new("Smtp", "smtp.mailgun.org", UserName: "postmaster@example.com", Secret: Password, From: "custodia@example.com", To: "it@example.com");

    [Fact]
    public async Task Email_settings_hide_the_password_and_never_send_it_somewhere_new()
    {
        Assert.Equal(("Off", 0, true), ((await Get()).Email.Method, (await Get()).Email.Version, (await Get()).CanKeepSecrets));
        Assert.Equal(204, (await Put("email", Mailgun, 0)).Status);
        var email = (await Get()).Email;
        Assert.Equal(("Smtp", "smtp.mailgun.org", 587, true, 1), (email.Method, email.Host, email.Port, email.HasSecret, email.Version));

        // Leaving the password blank keeps it, but only for the same server and account.
        Assert.Equal(204, (await Put("email", Mailgun with { Secret = null, Hour = 9 }, 1)).Status);
        Assert.True((await Get()).Email.HasSecret);
        foreach (var moved in new[] { Mailgun with { Host = "evil.example.com" }, Mailgun with { UserName = "other" }, Mailgun with { Port = 2525 }, Mailgun with { Security = "SslOnConnect" } })
        {
            var (status, body) = await Put("email", moved with { Secret = null }, 2);
            Assert.Equal(422, status);
            Assert.Contains("again", body);
        }
        Assert.Equal(409, (await Put("email", Mailgun, 1)).Status);

        await using var db = api.Database.Open();
        var row = await db.ServerSettings.AsNoTracking().SingleAsync(Ct);
        Assert.DoesNotContain(Password, row.Values + row.Secret);
        var audit = string.Join("\n", await db.AuditEvents.Where(a => a.RecordId == row.Id).Select(a => a.ChangesJson).ToListAsync(Ct));
        Assert.Contains("(hidden)", audit);
        Assert.Contains("smtp.mailgun.org", audit);
        Assert.DoesNotContain(Password, audit);
        Assert.DoesNotContain(row.Secret!, audit);
    }

    [Theory]
    [InlineData("From", "not an address", "StartTls")]
    [InlineData("Security", "custodia@example.com", "None")]
    [InlineData("Security", "custodia@example.com", "Whatever")]
    public async Task Unsafe_email_settings_are_refused(string field, string from, string security)
    {
        var (status, body) = await Put("email", Mailgun with { From = from, Security = security }, 0);
        Assert.Equal(422, status);
        Assert.Contains($"\"field\":\"{field}\"", body);
    }

    [Fact]
    public async Task The_apps_tests_use_the_real_list_of_providers()
    {
        static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
        var file = Path.Combine(Path.GetDirectoryName(Here())!, "../../app/test/email_providers.json");
        using var answer = JsonDocument.Parse(await _admin.GetStringAsync("/api/settings", Ct));
        var list = answer.RootElement.GetProperty("emailProviders");
        // After changing the list on purpose, run this with UPDATE_APP_LIST=1 and then the app's tests.
        if (Environment.GetEnvironmentVariable("UPDATE_APP_LIST") == "1") await File.WriteAllTextAsync(file, list.GetRawText() + "\n", Ct);
        using var kept = JsonDocument.Parse(await File.ReadAllTextAsync(file, Ct));
        Assert.True(JsonElement.DeepEquals(kept.RootElement, list), "The list of email providers changed. Update app/test/email_providers.json.");
    }

    [Fact]
    public async Task Every_listed_provider_and_method_can_be_saved_and_nothing_else()
    {
        var providers = (await Get()).EmailProviders;
        Assert.Equal(["Mailgun", "SendGrid", "AmazonSes", "Postmark", "Resend", "Smtp2Go", "Brevo", "SparkPost", "Mailjet", "Microsoft365", "GoogleWorkspace", "Custom"], providers.Select(p => p.Provider));
        var version = 0;
        foreach (var provider in providers)
            foreach (var method in new[] { "Smtp", "Api", "Microsoft365" })
            {
                var input = new EmailSettingsInput(method, provider.Methods.FirstOrDefault(m => m.Method == method)?.Host ?? "smtp.example.com", UserName: "someone@example.com", TenantId: Guid.NewGuid().ToString(), ClientId: Guid.NewGuid().ToString(),
                    Secret: Password, From: "custodia@example.com", Provider: provider.Provider,
                    Region: provider.Methods.FirstOrDefault(m => m.Method == method)?.Regions.FirstOrDefault()?.Region, Domain: "mg.example.com");
                var listed = provider.Methods.SingleOrDefault(m => m.Method == method);
                var (status, body) = await Put("email", input, version);
                Assert.Equal(listed is null ? 422 : 204, status);
                if (listed is null) { Assert.Contains("\"field\":\"Method\"", body); continue; }
                var email = (await Get()).Email;
                Assert.Equal((++version, provider.Provider, method), (email.Version, email.Provider, email.Method));

                // Each field it says is required really is.
                foreach (var field in listed.Required)
                {
                    var without = field switch
                    {
                        "host" => input with { Host = null }, "region" => input with { Region = "Mars" }, "domain" => input with { Domain = "nowhere" }, "userName" => input with { UserName = null }, "secret" => input with { Secret = null },
                        "tenantId" => input with { TenantId = null }, "clientId" => input with { ClientId = null }, "from" => input with { From = null }, _ => throw new InvalidOperationException(field),
                    };
                    // Turning email off forgets the saved secret, which would otherwise be kept.
                    if (field == "secret") Assert.Equal(204, (await Put("email", new EmailSettingsInput("Off"), version++)).Status);
                    (status, body) = await Put("email", without, version);
                    Assert.Equal(422, status);
                    Assert.Contains($"\"field\":\"{field}\"", body, StringComparison.OrdinalIgnoreCase);
                }
            }
        Assert.Equal(422, (await Put("email", Mailgun with { Provider = "Pigeon" }, version)).Status);
    }

    [Theory]
    [InlineData("smtp.mailgun.org", "Mailgun")]
    [InlineData("SMTP.EU.mailgun.org", "Mailgun")]
    [InlineData("smtp.sendgrid.net", "SendGrid")]
    [InlineData("email-smtp.ap-southeast-2.amazonaws.com", "AmazonSes")]
    [InlineData("smtp.postmarkapp.com", "Postmark")]
    [InlineData("smtp.resend.com", "Resend")]
    [InlineData("mail-au.smtp2go.com", "Smtp2Go")]
    [InlineData("smtp-relay.brevo.com", "Brevo")]
    [InlineData("smtp.sparkpostmail.com", "SparkPost")]
    [InlineData("in-v3.mailjet.com", "Mailjet")]
    [InlineData("smtp-relay.gmail.com", "GoogleWorkspace")]
    [InlineData("email-smtp.evil.example.com", "Custom")]
    [InlineData("smtp.mailgun.org.example.com", "Custom")]
    public async Task Settings_from_before_providers_keep_working(string host, string provider)
    {
        // An older app sends no provider, and an older server saved none.
        var older = Mailgun with { Host = host, UserName = provider switch { "SendGrid" => "apikey", "Resend" => "resend", "SparkPost" => "SMTP_Injection", _ => Mailgun.UserName } };
        Assert.Equal(204, (await Put("email", older, 0)).Status);
        await using var db = api.Database.Open();
        var values = System.Text.Json.Nodes.JsonNode.Parse(await db.ServerSettings.Select(s => s.Values).SingleAsync(Ct))!.AsObject();
        values.Remove("Provider");
        var text = values.ToJsonString();
        await db.ServerSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Values, text), Ct);

        var email = (await Get()).Email;
        Assert.Equal((provider, "Smtp", host, true), (email.Provider, email.Method, email.Host, email.HasSecret));
        // Both an older and a newer app can change something else and keep the password.
        Assert.Equal(204, (await Put("email", older with { Secret = null, Hour = 8 }, 1)).Status);
        Assert.Equal(204, (await Put("email", older with { Secret = null, Hour = 9, Provider = provider, Region = host.Contains("EU") ? "EU" : provider switch { "SendGrid" => "Global", "Smtp2Go" => "AU", "GoogleWorkspace" => "Relay", "Postmark" => "Transactional", "AmazonSes" => "ap-southeast-2", _ => "US" } }, 2)).Status);
        Assert.Equal(204, (await Put("email", older with { Secret = null, Hour = 10 }, 3)).Status);
        Assert.True((await Get()).Email.HasSecret);
    }

    [Fact]
    public async Task Postmarks_token_is_never_shown_as_the_user_name()
    {
        // As an older app sends it: the token in both boxes.
        var older = Mailgun with { Host = "smtp.postmarkapp.com", UserName = Password };
        Assert.Equal(204, (await Put("email", older, 0)).Status);
        Assert.Equal((null, true), ((await Get()).Email.UserName, (await Get()).Email.HasSecret)); // Get also checks that the password is nowhere in the answer
        await using var db = api.Database.Open();
        var row = await db.ServerSettings.AsNoTracking().SingleAsync(Ct);
        Assert.DoesNotContain(Password, row.Values + string.Join("\n", await db.AuditEvents.Where(a => a.RecordId == row.Id).Select(a => a.ChangesJson).ToListAsync(Ct)));

        // As an older server saved it.
        var values = row.Values.Replace("\"UserName\":null", $"\"UserName\":\"{Password}\"");
        Assert.Contains(Password, values);
        await db.ServerSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Values, values), Ct);
        Assert.Null((await Get()).Email.UserName);
        Assert.Equal(204, (await Put("email", older with { UserName = null, Secret = null, Hour = 9 }, 1)).Status);
        Assert.DoesNotContain(Password, await db.ServerSettings.Select(s => s.Values).SingleAsync(Ct));

        // An older app insists on a user name. The saved token works there without the password, and any other does not.
        Assert.Equal(204, (await Put("email", older with { Secret = null, Hour = 10 }, 2)).Status);
        Assert.Equal((null, true, 10), ((await Get()).Email.UserName, (await Get()).Email.HasSecret, (await Get()).Email.Hour));
        Assert.DoesNotContain(Password, await db.ServerSettings.Select(s => s.Values).SingleAsync(Ct));
        Assert.Equal(422, (await Put("email", older with { UserName = "another-token", Secret = null }, 3)).Status);

        await Restart(new() { ["Reminders:Host"] = "smtp.postmarkapp.com", ["Reminders:From"] = "a@example.com", ["Reminders:UserName"] = Password, ["Reminders:Password"] = Password });
        Assert.Null((await Get()).Email.UserName);
    }

    [Fact]
    public async Task Amazon_SES_keeps_both_secrets_hidden_and_can_change_to_a_role()
    {
        const string Session = "session-token-value";
        var keys = new EmailSettingsInput("Api", Provider: "AmazonSes", Region: "ap-southeast-2", UserName: "ASIATEST", Secret: Password, SessionToken: Session, From: "custodia@example.com", ConfigurationSet: "my-set");
        Assert.Equal(204, (await Put("email", keys, 0)).Status);
        await using var db = api.Database.Open();
        var row = await db.ServerSettings.AsNoTracking().SingleAsync(Ct);
        var everything = JsonSerializer.Serialize(await Get()) + row.Values + row.Secret + string.Join("\n", await db.AuditEvents.Where(a => a.RecordId == row.Id).Select(a => a.ChangesJson).ToListAsync(Ct));
        Assert.DoesNotContain(Password, everything);
        Assert.DoesNotContain(Session, everything);
        Assert.Equal(("ASIATEST", "my-set", true), ((await Get()).Email.UserName, (await Get()).Email.ConfigurationSet, (await Get()).Email.HasSecret));

        Assert.Equal(204, (await Put("email", keys with { Secret = null, SessionToken = null, Hour = 9 }, 1)).Status); // keeps both
        Assert.Equal(422, (await Put("email", keys with { Secret = null }, 2)).Status); // a new session needs its own secret
        Assert.Equal(422, (await Put("email", keys with { Secret = null, SessionToken = null, Region = "us-east-1" }, 2)).Status);
        Assert.Equal(204, (await Put("email", keys with { UserName = null, Secret = null, SessionToken = null, Region = "us-east-1" }, 2)).Status);
        Assert.Equal((null, "us-east-1", false), ((await Get()).Email.UserName, (await Get()).Email.Region, (await Get()).Email.HasSecret));
    }

    [Fact]
    public async Task Microsoft_365_can_use_smtp_or_the_servers_certificate()
    {
        var input = new EmailSettingsInput("Smtp", Provider: "Microsoft365", TenantId: "contoso.example.com", ClientId: Guid.NewGuid().ToString(), Secret: Password, From: "custodia@example.com");
        Assert.Equal(204, (await Put("email", input, 0)).Status);
        Assert.Equal(("smtp.office365.com", input.TenantId, true, false), ((await Get()).Email.Host, (await Get()).Email.TenantId, (await Get()).Email.HasSecret, (await Get()).HasMicrosoftCertificate));
        // An app that only knows mail servers keeps the rest.
        Assert.Equal(204, (await Put("email", Mailgun with { Host = "smtp.office365.com", UserName = null, Secret = null, Hour = 9 }, 1)).Status);
        Assert.Equal(("Microsoft365", input.TenantId, true, 9), ((await Get()).Email.Provider, (await Get()).Email.TenantId, (await Get()).Email.HasSecret, (await Get()).Email.Hour));
        Assert.Equal(422, (await Put("email", input with { Secret = null, Method = "Microsoft365" }, 2)).Status); // another method needs it again
        var (status, body) = await Put("email", input with { UseCertificate = true }, 2);
        Assert.Equal(422, status);
        Assert.Contains("UseCertificate", body, StringComparison.OrdinalIgnoreCase);

        await Restart(new() { ["Microsoft:CertificatePath"] = "/certificates/custodia.pem" });
        Assert.True((await Get()).HasMicrosoftCertificate);
        Assert.Equal(204, (await Put("email", input with { UseCertificate = true, Method = "Microsoft365", Secret = null }, 2)).Status);
        Assert.Equal((true, false), ((await Get()).Email.UseCertificate, (await Get()).Email.HasSecret)); // the old secret is gone
    }

    [Fact]
    public async Task An_app_that_does_not_know_about_providers_keeps_the_provider_and_stream()
    {
        var named = Mailgun with { Provider = "Postmark", Region = "Transactional", Host = null, UserName = null, Stream = "alerts" };
        Assert.Equal(204, (await Put("email", named, 0)).Status);
        async Task<(string?, string?, string?)> Kept() { var e = (await Get()).Email; return (e.Provider, e.Region, e.Stream); }

        var older = Mailgun with { Host = "smtp.postmarkapp.com", UserName = null, Secret = null, Hour = 9 };
        Assert.Equal(204, (await Put("email", older, 1)).Status);
        Assert.Equal(("Postmark", "Transactional", "alerts"), await Kept());
        // A new token, and another port.
        Assert.Equal(204, (await Put("email", older with { UserName = "new-token", Secret = "new-token", Port = 2525 }, 2)).Status);
        Assert.Equal(("Postmark", "Transactional", "alerts"), await Kept());
        // An app that does know can still remove it, and another mail server does not inherit it.
        Assert.Equal(204, (await Put("email", named with { Port = 2525, Secret = null, Stream = null }, 3)).Status);
        Assert.Null((await Get()).Email.Stream);
        Assert.Equal(204, (await Put("email", named, 4)).Status);
        Assert.Equal(204, (await Put("email", Mailgun with { Host = "mail.example.com" }, 5)).Status);
        Assert.Null((await Get()).Email.Stream);
        Assert.Null((await Get()).Email.Region);
    }

    [Theory]
    [InlineData("Postmark", "Broadcast", "smtp-broadcasts.postmarkapp.com", null)]
    [InlineData("Mailgun", "EU", "smtp.eu.mailgun.org", "postmaster@example.com")]
    [InlineData("SendGrid", "EU", "smtp.eu.sendgrid.net", "apikey")]
    public async Task Settings_saved_before_a_provider_had_regions_can_still_be_changed(string provider, string region, string host, string? user)
    {
        var named = Mailgun with { Provider = provider, Region = region, Host = null, UserName = user, To = null };
        Assert.Equal(204, (await Put("email", named, 0)).Status);
        await using var db = api.Database.Open();
        var values = (await db.ServerSettings.AsNoTracking().SingleAsync(Ct)).Values;
        var before = values.Replace($"\"Region\":\"{region}\"", "\"Region\":null");
        Assert.NotEqual(values, before);
        await db.ServerSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Values, before), Ct);

        Assert.Equal(204, (await Put("email", Mailgun with { Host = host, UserName = user, Secret = null, To = null, Hour = 9 }, 1)).Status);
        var now = (await Get()).Email;
        Assert.Equal((provider, region, host, 9, true), (now.Provider, now.Region, now.Host, now.Hour, now.HasSecret));
    }

    [Fact]
    public async Task A_saved_secret_is_not_reused_for_another_provider_or_method()
    {
        var both = Mailgun with { Provider = "Mailgun", Region = "US", TenantId = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString() };
        Assert.Equal(204, (await Put("email", both, 0)).Status);
        foreach (var moved in new[] { both with { Provider = "Postmark" }, both with { Provider = "Microsoft365", Method = "Microsoft365" } })
        {
            var (status, body) = await Put("email", moved with { Secret = null }, 1);
            Assert.Equal(422, status);
            Assert.Contains("again", body);
        }
    }

    [Fact]
    public async Task Test_email_arrives_and_a_failure_is_explained()
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await _admin.PostAsJsonAsync("/api/settings/email/test", new EmailTestRequest("me@example.com"), Ct)).StatusCode);
        using (var server = new MailServer())
        {
            Assert.Equal(204, (await Put("email", new EmailSettingsInput("Smtp", "127.0.0.1", server.Port, "None", From: "custodia@example.com"), 0)).Status);
            var sent = await (await _admin.PostAsJsonAsync("/api/settings/email/test", new EmailTestRequest("me@example.com"), Ct)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<EmailTestResult>(Ct);
            Assert.Equal("Accepted", sent!.Delivery);
            Assert.NotEmpty(sent.MessageId!);
            Assert.Contains("RCPT TO:<me@example.com>", await server.Received);
        }
        var failed = await _admin.PostAsJsonAsync("/api/settings/email/test", new EmailTestRequest("me@example.com"), Ct);
        var text = await failed.Content.ReadAsStringAsync(Ct);
        Assert.Contains("could not be reached", text);
        Assert.Contains("\"delivery\":\"Rejected\"", text);
        using (var silent = new MailServer(accepted: "drop"))
        {
            Assert.Equal(204, (await Put("email", new EmailSettingsInput("Smtp", "127.0.0.1", silent.Port, "None", From: "custodia@example.com"), 1)).Status);
            var unknown = await _admin.PostAsJsonAsync("/api/settings/email/test", new EmailTestRequest("me@example.com"), Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
            Assert.Contains("\"delivery\":\"Unknown\"", await unknown.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task Test_emails_are_limited_and_only_for_administrators()
    {
        await Restart(new() { ["Limits:TestEmailsPerMinute"] = "2" });
        async Task<HttpStatusCode> Try(HttpClient who, string to = "me@example.com") => (await who.PostAsJsonAsync("/api/settings/email/test", new EmailTestRequest(to), Ct)).StatusCode;
        // Neither of these uses up a try.
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Forbidden, await Try(await api.As("Asset Manager")));
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.UnprocessableEntity, await Try(_admin, "nobody"));
        Assert.Equal([HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.TooManyRequests], [await Try(_admin), await Try(_admin), await Try(_admin)]);
    }

    [Fact]
    public async Task Replies_can_go_elsewhere_and_older_apps_keep_that()
    {
        Assert.Contains("ReplyTo", (await Put("email", Mailgun with { Provider = "Mailgun", Region = "US", ReplyTo = "nobody" }, 0)).Body);
        Assert.Equal(204, (await Put("email", Mailgun with { Provider = "Mailgun", Region = "US", ReplyTo = "help@example.com" }, 0)).Status);
        Assert.Equal(204, (await Put("email", Mailgun with { Secret = null, Hour = 9 }, 1)).Status);
        Assert.Equal(("help@example.com", 9), ((await Get()).Email.ReplyTo, (await Get()).Email.Hour));
        // This one knows about providers, but not about replies.
        Assert.Equal(204, (await Put("email", Mailgun with { Provider = "Mailgun", Region = "US", Secret = null }, 2)).Status);
        Assert.Equal("help@example.com", (await Get()).Email.ReplyTo);
        Assert.Equal(204, (await Put("email", Mailgun with { Provider = "Mailgun", Region = "US", Secret = null, ReplyTo = "" }, 3)).Status);
        Assert.Null((await Get()).Email.ReplyTo);
    }

    [Fact]
    public async Task Storage_is_tried_before_it_is_saved_and_older_buckets_stay_readable()
    {
        var (first, second) = (await s3.NewBucket(), await s3.NewBucket());
        var input = new StorageSettingsInput("S3", first, Endpoint: s3.Address, AccessKey: S3Server.Key, SecretKey: "wrong", AllowHttp: true);
        Assert.Equal(503, (await Put("storage", input, 0)).Status);
        Assert.Equal(422, (await Put("storage", input with { AllowHttp = false }, 0)).Status);
        Assert.Equal(422, (await Put("storage", input with { SecretKey = null }, 0)).Status);
        Assert.Equal("Folder", (await Get()).Storage.Kind);

        Assert.Equal(204, (await Put("storage", input with { SecretKey = S3Server.Secret }, 0)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PostAsync("/api/settings/storage/test", null, Ct)).StatusCode);
        Assert.Empty(await s3.Files(first)); // the test cleans up after itself
        var asset = await StorageTests.NewAsset(_admin);
        var stored = await StorageTests.Upload(_admin, asset);
        Assert.Equal([$"attachments/{stored:N}"], await s3.Files(first));

        // The same keys at another bucket must be typed again.
        Assert.Equal(422, (await Put("storage", input with { Bucket = second, SecretKey = null }, 1)).Status);
        Assert.Equal(204, (await Put("storage", input with { Bucket = second, SecretKey = S3Server.Secret }, 1)).Status);
        Assert.Equal([first], (await Get()).Storage.Older);
        Assert.Equal(HttpStatusCode.OK, (await StorageTests.Get(_admin, stored)).StatusCode);
        Assert.Equal(204, (await Put("storage", new StorageSettingsInput("Folder"), 2)).Status);
        await Restart([]); // the saved settings and key survive a restart
        Assert.Equal(HttpStatusCode.OK, (await StorageTests.Get(_admin, stored)).StatusCode);

        // Without the encryption key the secret is gone, and Custodia says what to do.
        await Restart(new() { ["Secrets:KeyPath"] = Path.Combine(api.Files, "other-keys") });
        Assert.Contains("Enter it again", await (await StorageTests.Get(_admin, stored)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Settings_in_the_environment_take_priority()
    {
        Assert.Equal(204, (await Put("email", Mailgun, 0)).Status);
        await Restart(new() { ["Reminders:Host"] = "mail.internal", ["Reminders:From"] = "a@example.com", ["Storage:Provider"] = "FileSystem", ["Secrets:KeyPath"] = "" });
        var settings = await Get();
        Assert.Equal((true, "mail.internal", true, false), (settings.Email.ManagedByServer, settings.Email.Host, settings.Storage.ManagedByServer, settings.CanKeepSecrets));
        Assert.Equal(422, (await Put("email", Mailgun, 1)).Status);
        Assert.Equal(422, (await Put("storage", new StorageSettingsInput("Folder"), 0)).Status);
    }

    [Fact]
    public async Task Only_one_of_several_changes_made_at_once_is_kept()
    {
        for (var version = 0; version < 6; version++)
        {
            var results = await Task.WhenAll(Enumerable.Range(1, 6).Select(day => Put("email", Mailgun with { Days = version * 10 + day }, version)));
            Assert.Equal([204, 409, 409, 409, 409, 409], results.Select(r => r.Status).Order());
            var kept = Array.FindIndex(results, r => r.Status == 204) + 1;
            Assert.Equal((version + 1, version * 10 + kept), ((await Get()).Email.Version, (await Get()).Email.Days));
        }
    }

    [Fact]
    public async Task Settings_read_during_a_change_come_with_their_own_version()
    {
        Assert.Equal(204, (await Put("email", Mailgun with { Days = 1 }, 0)).Status);
        using var done = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 4).Select(async _ =>
        {
            var seen = new List<(int Version, int Days)>();
            while (!done.IsCancellationRequested) { var email = (await Get()).Email; seen.Add((email.Version, email.Days)); }
            return seen;
        }).ToList();
        for (var version = 1; version < 60; version++) Assert.Equal(204, (await Put("email", Mailgun with { Days = version + 1 }, version)).Status);
        await done.CancelAsync();
        var all = (await Task.WhenAll(readers)).SelectMany(r => r).ToList();
        Assert.True(all.Distinct().Count() > 5, "The reads did not overlap the changes.");
        Assert.All(all, read => Assert.Equal(read.Version, read.Days)); // each change set the days to its own version
    }

    [Fact]
    public async Task A_server_without_a_key_folder_refuses_passwords()
    {
        await Restart(new() { ["Secrets:KeyPath"] = "" });
        var (status, body) = await Put("email", Mailgun, 0);
        Assert.Equal(422, status);
        Assert.Contains("Secrets__KeyPath", body);
    }

    [Fact]
    public async Task Only_system_administrators_may_see_or_change_settings()
    {
        var other = await api.As("Asset Administrator");
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync("/api/settings", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PutAsJsonAsync("/api/settings/email", Mailgun, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync("/api/settings/storage/test", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync("/api/settings", Ct)).StatusCode);
    }

    private sealed class Microsoft(params (HttpStatusCode, string)[] replies) : HttpMessageHandler
    {
        public List<(string Url, string Body, string? Authorization)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.RequestUri!.AbsoluteUri, await request.Content!.ReadAsStringAsync(ct), request.Headers.Authorization?.ToString()));
            var (status, body) = replies[Calls.Count - 1];
            return new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly EmailSettings Microsoft365 = new EmailSettings
    {
        Method = EmailMethod.Microsoft365, TenantId = "contoso.example.com", ClientId = "11111111-2222-3333-4444-555555555555", Secret = Password, From = "custodia@example.com",
    }.Checked();

    private static Task Send(HttpMessageHandler handler) =>
        new EmailSender(new MicrosoftGraph(new HttpClient(handler), new ConfigurationBuilder().Build()), null!).SendAsync(Microsoft365, new("a@example.com, b@example.com", "Hello", "Text"), Ct);

    [Fact]
    public async Task Microsoft_365_email_signs_in_as_the_app_and_sends_from_the_mailbox()
    {
        var microsoft = new Microsoft((HttpStatusCode.OK, """{"access_token":"tok"}"""), (HttpStatusCode.Accepted, ""));
        await Send(microsoft);
        Assert.Equal("https://login.microsoftonline.com/contoso.example.com/oauth2/v2.0/token", microsoft.Calls[0].Url);
        Assert.Contains("grant_type=client_credentials", microsoft.Calls[0].Body);
        Assert.Equal(("https://graph.microsoft.com/v1.0/users/custodia%40example.com/sendMail", "Bearer tok"), (microsoft.Calls[1].Url, microsoft.Calls[1].Authorization));
        var message = JsonDocument.Parse(microsoft.Calls[1].Body).RootElement.GetProperty("message");
        Assert.Equal(["a@example.com", "b@example.com"], message.GetProperty("toRecipients").EnumerateArray().Select(r => r.GetProperty("emailAddress").GetProperty("address").GetString()!));
    }

    [Theory]
    [InlineData("expired", 401, """{"error":"invalid_client","error_description":"AADSTS7000222: The provided client secret keys are expired."}""")]
    [InlineData("not its ID", 401, """{"error":"invalid_client","error_description":"AADSTS7000215: Invalid client secret provided."}""")]
    [InlineData("no details", 502, "<html>bad gateway</html>")]
    public async Task Microsoft_sign_in_problems_say_what_to_fix(string expected, int status, string body)
    {
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Send(new Microsoft(((HttpStatusCode)status, body))));
        Assert.Contains(expected, e.Message);
        Assert.DoesNotContain(Password, e.ToString());
    }

    [Fact]
    public async Task Missing_microsoft_permission_is_explained()
    {
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Send(new Microsoft((HttpStatusCode.OK, """{"access_token":"tok"}"""),
            (HttpStatusCode.Forbidden, """{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}"""))));
        Assert.Contains("ErrorAccessDenied", e.Message);
    }
}
