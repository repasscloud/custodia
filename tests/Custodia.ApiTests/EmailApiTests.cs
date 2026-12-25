using System.Net;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using DotNet.Testcontainers.Builders;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>What is sent to each provider's web API, and what its answers mean. No real provider is contacted.</summary>
public sealed class EmailApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Key = "key-very-secret";

    private sealed class Provider(HttpStatusCode status, string body, Exception? failure = null, string? id = null, string? errorType = null) : HttpMessageHandler
    {
        public HttpRequestMessage Request = null!;
        public string Body = "";
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            (Request, Body) = (request, await request.Content!.ReadAsStringAsync(ct));
            if (failure is not null) throw failure;
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
            if (id is not null) response.Headers.Add("X-Message-Id", id);
            if (errorType is not null) response.Headers.Add("X-Amzn-ErrorType", errorType);
            return response;
        }
    }

    private static Task<string?> Send(EmailSettings settings, HttpMessageHandler provider) =>
        new EmailSender(null!, new EmailApis(new HttpClient(provider))).SendAsync(settings.Checked(), new("Ann <ann@example.com>, bob@example.com, ANN@example.com", "Überfällig", "Line one\nLine two"), Ct);

    private static async Task<string> Problem(EmailSettings settings, HttpMessageHandler provider)
    {
        var message = (await Assert.ThrowsAsync<IntegrationException>(() => Send(settings, provider))).Message;
        Assert.DoesNotContain(Key, message);
        return message;
    }

    private static EmailSettings Mailgun(string region) => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.Mailgun, Region = region, Domain = "mg.example.com", Secret = Key, From = "Custodia <custodia@example.com>" };

    [Theory]
    [InlineData("US", "api.mailgun.net", "smtp.mailgun.org")]
    [InlineData("eu", "api.eu.mailgun.net", "smtp.eu.mailgun.org")]
    [InlineData("AU", "api.au.mailgun.net", "smtp.au.mailgun.org")]
    public async Task Mailgun_uses_the_region_and_returns_its_message_id(string region, string api, string smtp)
    {
        var provider = new Provider(HttpStatusCode.OK, """{"id":"<1.2@mg.example.com>","message":"Queued. Thank you."}""");
        Assert.Equal("<1.2@mg.example.com>", await Send(Mailgun(region), provider));
        Assert.Equal((HttpMethod.Post, $"https://{api}/v3/mg.example.com/messages"), (provider.Request.Method, provider.Request.RequestUri!.AbsoluteUri));
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("api:" + Key)), provider.Request.Headers.Authorization!.ToString());
        Assert.StartsWith("multipart/form-data", provider.Request.Content!.Headers.ContentType!.ToString());
        foreach (var (name, value) in new[] { ("from", "Custodia <custodia@example.com>"), ("to", "ann@example.com"), ("to", "bob@example.com"), ("subject", "Überfällig"), ("text", "Line one\nLine two") })
            Assert.Matches($"name=\"{name}\"\r\n\r\n[^\r]*{value}", provider.Body);

        var mail = (Mailgun(region) with { Method = EmailMethod.Smtp, UserName = "postmaster@mg.example.com" }).Checked();
        Assert.Equal((smtp, "postmaster@mg.example.com"), (mail.Host, mail.UserName));
    }

    [Theory]
    [InlineData(401, "Forbidden", "refused the sending key")]
    [InlineData(403, "", "US region")]
    [InlineData(404, """{"message":"Domain not found: mg.example.com"}""", "does not know the domain mg.example.com")]
    [InlineData(400, """{"message":"to parameter is not a valid address, key-very-secret"}""", "not a valid address, (hidden)")]
    [InlineData(420, "", "limiting")]
    [InlineData(429, """{"message":"Too many requests"}""", "limiting")]
    [InlineData(500, "<html>oops</html>", "may still have been sent")]
    [InlineData(503, "", "Try again later")]
    [InlineData(302, "", "refused the message (302)")]
    public async Task Mailgun_problems_say_what_to_fix(int status, string body, string expected) =>
        Assert.Contains(expected, await Problem(Mailgun("US"), new Provider((HttpStatusCode)status, body)));

    private static EmailSettings SendGrid(string region) => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.SendGrid, Region = region, Secret = Key, From = "Custodia <custodia@example.com>" };

    [Theory]
    [InlineData("Global", "api.sendgrid.com", "smtp.sendgrid.net")]
    [InlineData("EU", "api.eu.sendgrid.com", "smtp.eu.sendgrid.net")]
    public async Task SendGrid_uses_the_region_and_never_needs_a_user_name(string region, string api, string smtp)
    {
        var provider = new Provider(HttpStatusCode.Accepted, "", id: "abc.123");
        Assert.Equal("abc.123", await Send(SendGrid(region), provider));
        Assert.Equal(($"https://{api}/v3/mail/send", $"Bearer {Key}"), (provider.Request.RequestUri!.AbsoluteUri, provider.Request.Headers.Authorization!.ToString()));
        var sent = JsonDocument.Parse(provider.Body).RootElement;
        // SendGrid refuses a message that names the same address twice.
        Assert.Equal(["ann@example.com", "bob@example.com"], sent.GetProperty("personalizations")[0].GetProperty("to").EnumerateArray().Select(t => t.GetProperty("email").GetString()!));
        Assert.Equal(("custodia@example.com", "Custodia"), (sent.GetProperty("from").GetProperty("email").GetString(), sent.GetProperty("from").GetProperty("name").GetString()));
        Assert.Equal(("Überfällig", "text/plain", "Line one\nLine two"), (sent.GetProperty("subject").GetString(), sent.GetProperty("content")[0].GetProperty("type").GetString(), sent.GetProperty("content")[0].GetProperty("value").GetString()));

        foreach (var typed in new[] { null, "someone" })
        {
            var mail = (SendGrid(region) with { Method = EmailMethod.Smtp, UserName = typed }).Checked();
            Assert.Equal((smtp, "apikey", Key), (mail.Host, mail.UserName, mail.Secret));
        }
    }

    [Theory]
    [InlineData(401, """{"errors":[{"message":"The provided authorization grant is invalid, expired, or revoked","field":null}]}""", "invalid, expired, or revoked")]
    [InlineData(403, """{"errors":[{"message":"The from address does not match a verified Sender Identity.","field":"from"}]}""", "sender address or its domain is verified")]
    [InlineData(400, """{"errors":[{"message":"Bad one"},{"message":"Bad two"}]}""", "Bad one Bad two")]
    [InlineData(413, "", "too large")]
    [InlineData(429, """{"errors":[{"message":"too many requests"}]}""", "limiting")]
    [InlineData(503, "", "Try again later")]
    [InlineData(200, "", "refused the message (200)")]
    public async Task SendGrid_problems_say_what_to_fix(int status, string body, string expected) =>
        Assert.Contains(expected, await Problem(SendGrid("Global"), new Provider((HttpStatusCode)status, body)));

    private static EmailSettings Postmark(string? stream = null) => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.Postmark, Secret = Key, From = "Custodia <custodia@example.com>", Stream = stream };

    [Theory]
    [InlineData(null, "outbound")]
    [InlineData("asset-reminders", "asset-reminders")]
    public async Task Postmark_uses_the_stream_and_returns_its_message_id(string? stream, string sentTo)
    {
        var provider = new Provider(HttpStatusCode.OK, """{"ErrorCode":0,"Message":"OK","MessageID":"c1d417be","To":"ann@example.com"}""");
        Assert.Equal("c1d417be", await Send(Postmark(stream), provider));
        Assert.Equal(("https://api.postmarkapp.com/email", Key), (provider.Request.RequestUri!.AbsoluteUri, provider.Request.Headers.GetValues("X-Postmark-Server-Token").Single()));
        var sent = JsonDocument.Parse(provider.Body).RootElement;
        string? Sent(string name) => sent.GetProperty(name).GetString();
        Assert.Equal((sentTo, "Überfällig", "Line one\nLine two"), (Sent("MessageStream"), Sent("Subject"), Sent("TextBody")));
        Assert.Contains("ann@example.com", Sent("To"));
        Assert.Contains("bob@example.com", Sent("To"));
        Assert.Contains("custodia@example.com", Sent("From"));
    }

    [Theory]
    [InlineData(401, """{"ErrorCode":10,"Message":"Request does not contain a valid Server token."}""", "not an account one")]
    [InlineData(422, """{"ErrorCode":400,"Message":"The 'From' address you supplied is not a Sender Signature on your account."}""", "Verify it")]
    [InlineData(422, """{"ErrorCode":1235,"Message":"The stream provided does not exist on this server."}""", "no usable stream called outbound")]
    [InlineData(422, """{"ErrorCode":412,"Message":"Your account is pending approval."}""", "not approved this account")]
    [InlineData(422, """{"ErrorCode":406,"Message":"Inactive recipient."}""", "blocked a recipient")]
    [InlineData(422, """{"ErrorCode":300,"Message":"Zero recipients specified"}""", "Zero recipients")]
    [InlineData(200, """{"ErrorCode":300,"Message":"Invalid email request"}""", "Invalid email request")]
    [InlineData(200, "<html>a login page</html>", "refused the message (200)")]
    [InlineData(429, "", "limiting")]
    [InlineData(503, """{"ErrorCode":100,"Message":"Maintenance"}""", "Try again later")]
    public async Task Postmark_problems_say_what_to_fix(int status, string body, string expected) =>
        Assert.Contains(expected, await Problem(Postmark(), new Provider((HttpStatusCode)status, body)));

    [Fact]
    public void Postmark_over_smtp_uses_the_host_for_its_kind_of_stream_and_hides_the_token()
    {
        EmailSettings Smtp(string kind, string? user = null) => (Postmark() with { Method = EmailMethod.Smtp, Region = kind, UserName = user }).Checked();
        Assert.Equal(("smtp.postmarkapp.com", null, Key), (Smtp("Transactional").Host, Smtp("Transactional").UserName, Smtp("Transactional").LoginName));
        Assert.Equal("smtp-broadcasts.postmarkapp.com", Smtp("Broadcast").Host);
        Assert.Null(Smtp("Transactional", Key).UserName); // typed into both boxes
        Assert.Equal(("access-key", "access-key"), (Smtp("Transactional", "access-key").UserName, Smtp("Transactional", "access-key").LoginName));
    }

    [Theory]
    [InlineData(EmailMethod.Smtp, "Broadcast", null)]
    [InlineData(EmailMethod.Api, null, "broadcast")]
    public void Reminders_never_go_through_a_broadcast_stream(EmailMethod method, string? kind, string? stream)
    {
        var settings = Postmark(stream) with { Method = method, Region = kind };
        settings.Checked();
        Assert.Equal("To", Assert.Throws<DomainException>(() => (settings with { To = "it@example.com" }).Checked()).Field);
    }

    [Fact]
    public void A_stream_cannot_smuggle_in_another_header() =>
        Assert.Equal("Stream", Assert.Throws<DomainException>(() => Postmark("a\r\nBcc: x@example.com").Checked()).Field);

    private static EmailSettings Resend() => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.Resend, Secret = Key, From = "Custodia <custodia@example.com>" };

    [Fact]
    public async Task Resend_needs_only_a_key_and_returns_its_message_id()
    {
        var provider = new Provider(HttpStatusCode.OK, """{"id":"49a3999c"}""");
        Assert.Equal("49a3999c", await Send(Resend() with { Host = "evil.example.com" }, provider));
        Assert.Equal(("https://api.resend.com/emails", $"Bearer {Key}"), (provider.Request.RequestUri!.AbsoluteUri, provider.Request.Headers.Authorization!.ToString()));
        Assert.Equal("Custodia", provider.Request.Headers.UserAgent.ToString()); // it answers 403 without one
        var sent = JsonDocument.Parse(provider.Body).RootElement;
        Assert.Equal(2, sent.GetProperty("to").GetArrayLength());
        Assert.Contains("ann@example.com", sent.GetProperty("to")[0].GetString());
        Assert.Contains("custodia@example.com", sent.GetProperty("from").GetString());
        Assert.Equal(("Überfällig", "Line one\nLine two"), (sent.GetProperty("subject").GetString(), sent.GetProperty("text").GetString()));

        // Its mail server and user name are always the same, whatever is sent here.
        var mail = (Resend() with { Method = EmailMethod.Smtp, Host = "evil.example.com", UserName = "someone" }).Checked();
        Assert.Equal(("smtp.resend.com", "resend", Key), (mail.Host, mail.UserName, mail.Secret));
    }

    [Theory]
    [InlineData(401, """{"statusCode":401,"name":"missing_api_key","message":"Missing API Key"}""", "refused the API key")]
    [InlineData(400, """{"statusCode":400,"name":"validation_error","message":"API key is invalid"}""", "refused the API key")]
    [InlineData(403, """{"statusCode":403,"name":"restricted_api_key","message":"API key is not active"}""", "refused the API key")]
    [InlineData(403, """{"statusCode":403,"name":"validation_error","message":"The example.com domain is not verified."}""", "domain is verified in Resend")]
    [InlineData(429, """{"statusCode":429,"name":"daily_quota_exceeded","message":"You have exceeded your daily email sending quota."}""", "limit is used up")]
    [InlineData(429, """{"statusCode":429,"name":"rate_limit_exceeded","message":"Too many requests."}""", "limiting")]
    [InlineData(422, """{"statusCode":422,"name":"invalid_attachment","message":"Bad file key-very-secret"}""", "refused the message (422). It said: Bad file (hidden)")]
    [InlineData(500, """{"statusCode":500,"name":"application_error","message":"An unexpected error occurred."}""", "may still have been sent")]
    [InlineData(503, "", "Try again later")]
    [InlineData(200, "<html>a login page</html>", "refused the message (200)")]
    public async Task Resend_problems_say_what_to_fix(int status, string body, string expected) =>
        Assert.Contains(expected, await Problem(Resend(), new Provider((HttpStatusCode)status, body)));

    private static EmailSettings Brevo() => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.Brevo, Secret = Key, From = $"{new string('N', 80)} <custodia@example.com>" };

    [Fact]
    public async Task Brevo_needs_only_a_key_and_returns_its_message_id()
    {
        var provider = new Provider(HttpStatusCode.Created, """{"messageId":"<2026@smtp-relay.mailin.fr>"}""");
        Assert.Equal("<2026@smtp-relay.mailin.fr>", await Send(Brevo() with { Host = "evil.example.com" }, provider));
        Assert.Equal(("https://api.brevo.com/v3/smtp/email", Key), (provider.Request.RequestUri!.AbsoluteUri, provider.Request.Headers.GetValues("api-key").Single()));
        var sent = JsonDocument.Parse(provider.Body).RootElement;
        Assert.Equal(2, sent.GetProperty("to").GetArrayLength());
        Assert.Equal(("custodia@example.com", 70), (sent.GetProperty("sender").GetProperty("email").GetString(), sent.GetProperty("sender").GetProperty("name").GetString()!.Length)); // longer names are refused
        Assert.Equal(("Überfällig", "Line one\nLine two"), (sent.GetProperty("subject").GetString(), sent.GetProperty("textContent").GetString()));
        var mail = (Brevo() with { Method = EmailMethod.Smtp, Host = "evil.example.com", UserName = "someone" }).Checked();
        Assert.Equal(("smtp-relay.brevo.com", "someone"), (mail.Host, mail.UserName));
    }

    [Theory]
    [InlineData(400, """{"code":"invalid_parameter","message":"Sender not valid key-very-secret"}""", "verified there. It said: Sender not valid (hidden)")]
    [InlineData(400, """{"code":"not_enough_credits","message":"Not enough credits"}""", "limit is used up")]
    [InlineData(402, "", "limit is used up")]
    [InlineData(401, """{"code":"unauthorized","message":"Key not found"}""", "not an SMTP key")]
    [InlineData(403, "", "may send transactional email")]
    [InlineData(429, "", "limiting")]
    [InlineData(500, "", "may still have been sent")]
    [InlineData(503, "", "Try again later")]
    [InlineData(200, "<html>a login page</html>", "refused the message (200)")]
    public async Task Brevo_problems_say_what_to_fix(int status, string body, string expected) =>
        Assert.Contains(expected, await Problem(Brevo(), new Provider((HttpStatusCode)status, body)));

    private static EmailSettings Mailjet() => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.Mailjet, UserName = "public-key", Secret = Key, From = "Custodia <custodia@example.com>" };

    [Fact]
    public async Task Mailjet_needs_both_keys_and_returns_its_message_id()
    {
        var provider = new Provider(HttpStatusCode.OK, """{"Messages":[{"Status":"success","To":[{"Email":"ann@example.com","MessageUUID":"123","MessageID":1152921511742440156}]}]}""");
        Assert.Equal("1152921511742440156", await Send(Mailjet() with { Host = "evil.example.com" }, provider));
        Assert.Equal("https://api.mailjet.com/v3.1/send", provider.Request.RequestUri!.AbsoluteUri);
        Assert.Equal($"public-key:{Key}", Encoding.UTF8.GetString(Convert.FromBase64String(provider.Request.Headers.Authorization!.Parameter!)));
        var sent = JsonDocument.Parse(provider.Body).RootElement.GetProperty("Messages")[0];
        Assert.Equal(2, sent.GetProperty("To").GetArrayLength());
        Assert.Equal(("custodia@example.com", "Custodia"), (sent.GetProperty("From").GetProperty("Email").GetString(), sent.GetProperty("From").GetProperty("Name").GetString()));
        Assert.Equal(("Überfällig", "Line one\nLine two"), (sent.GetProperty("Subject").GetString(), sent.GetProperty("TextPart").GetString()));

        Assert.Equal("UserName", Assert.Throws<DomainException>(() => (Mailjet() with { UserName = null }).Checked()).Field);
        Assert.Equal("Secret", Assert.Throws<DomainException>(() => (Mailjet() with { Secret = null }).Checked()).Field);
        var mail = (Mailjet() with { Method = EmailMethod.Smtp, Host = "evil.example.com" }).Checked();
        Assert.Equal(("in-v3.mailjet.com", "public-key"), (mail.Host, mail.UserName));
    }

    [Theory]
    [InlineData(400, """{"Messages":[{"Status":"error","Errors":[{"ErrorCode":"mj-0013","StatusCode":400,"ErrorMessage":"Bad key-very-secret"}]}]}""", "refused the message (400)", "It said: Bad (hidden)")]
    [InlineData(403, """{"Messages":[{"Status":"error","Errors":[{"ErrorCode":"send-0008","StatusCode":403,"ErrorMessage":"Sender not authorized"}]}]}""", "did not accept the sender", "Sender not authorized")]
    [InlineData(200, """{"Messages":[{"Status":"error","Errors":[{"ErrorCode":"send-0008","ErrorMessage":"Sender not authorized"}]}]}""", "did not accept the sender", "Sender not authorized")]
    [InlineData(400, """{"ErrorCode":"mj-0002","StatusCode":400,"ErrorMessage":"Malformed JSON"}""", "refused the message (400)", "It said: Malformed JSON")]
    [InlineData(401, "", "refused the API key and secret key", "")]
    [InlineData(403, "", "permissions", "")]
    [InlineData(429, "", "limiting", "")]
    [InlineData(500, "", "may still have been sent", "")]
    [InlineData(503, "", "Try again later", "")]
    [InlineData(200, "<html>a login page</html>", "refused the message (200)", "")]
    public async Task Mailjet_problems_say_what_to_fix(int status, string body, string expected, string said)
    {
        var problem = await Problem(Mailjet(), new Provider((HttpStatusCode)status, body));
        Assert.Contains(expected, problem);
        Assert.Contains(said, problem);
    }

    private static EmailSettings Smtp2Go(string region = "Global") => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.Smtp2Go, Region = region, Secret = Key, From = "Custodia <custodia@example.com>" };

    [Theory]
    [InlineData("Global", "api.smtp2go.com", "mail.smtp2go.com")]
    [InlineData("AU", "au-api.smtp2go.com", "mail-au.smtp2go.com")]
    [InlineData("eu2", "eu2-api.smtp2go.com", "mail-eu2.smtp2go.com")]
    public async Task SMTP2GO_uses_the_region_and_returns_its_message_id(string region, string api, string smtp)
    {
        var provider = new Provider(HttpStatusCode.OK, """{"request_id":"r1","data":{"succeeded":2,"failed":0,"failures":[],"email_id":"1er8bV-6Tw0Mi-7h"}}""");
        Assert.Equal("1er8bV-6Tw0Mi-7h", await Send(Smtp2Go(region), provider));
        Assert.Equal(($"https://{api}/v3/email/send", Key), (provider.Request.RequestUri!.AbsoluteUri, provider.Request.Headers.GetValues("X-Smtp2go-Api-Key").Single()));
        var sent = JsonDocument.Parse(provider.Body).RootElement;
        Assert.Equal(2, sent.GetProperty("to").GetArrayLength());
        Assert.Contains("custodia@example.com", sent.GetProperty("sender").GetString());
        Assert.Equal(("Überfällig", "Line one\nLine two"), (sent.GetProperty("subject").GetString(), sent.GetProperty("text_body").GetString()));
        Assert.Equal((smtp, "someone"), ((Smtp2Go(region) with { Method = EmailMethod.Smtp, UserName = "someone" }).Checked() is var mail ? (mail.Host, mail.UserName) : default));
    }

    [Theory]
    [InlineData(1, 1, Failure.Unknown)] // some people have it, so it must never be sent again
    [InlineData(0, 2, Failure.Refused)]
    public async Task SMTP2GO_says_whether_anybody_got_it(int succeeded, int failed, Failure expected)
    {
        var answer = JsonSerializer.Serialize(new { data = new { succeeded, failed, failures = new[] { "no" }, email_id = "1" } });
        Assert.Equal(expected, (await Assert.ThrowsAsync<IntegrationException>(() => Send(Smtp2Go(), new Provider(HttpStatusCode.OK, answer)))).Failure);
    }

    [Theory]
    [InlineData(200, """{"data":{"succeeded":1,"failed":1,"failures":["bob@example.com is blocked"],"email_id":"1"}}""", "refused 1 of them. It said: bob@example.com is blocked")]
    [InlineData(200, """{"data":{"succeeded":0,"failed":2,"failures":["Sender not verified"],"email_id":"1"}}""", "domain or address is verified there. It said: Sender not verified")]
    [InlineData(400, """{"data":{"error_code":"E_ApiResponseCodes.ENDPOINT_PERMISSION_DENIED","error":"No permission"}}""", "/email/send permission")]
    [InlineData(400, """{"error":"Bad key-very-secret","error_code":"E_ApiResponseCodes.NON_VALIDATING_IN_PAYLOAD"}""", "It said: Bad (hidden)")]
    [InlineData(401, "", "refused the API key")]
    [InlineData(403, "", "/email/send permission")]
    [InlineData(429, "", "limiting")]
    [InlineData(500, "", "may still have been sent")]
    [InlineData(503, "", "Try again later")]
    [InlineData(200, "<html>a login page</html>", "refused the message (200)")]
    public async Task SMTP2GO_problems_say_what_to_fix(int status, string body, string expected) =>
        Assert.Contains(expected, await Problem(Smtp2Go(), new Provider((HttpStatusCode)status, body)));

    [Fact]
    public async Task A_provider_that_cannot_be_reached_or_does_not_answer_is_explained()
    {
        Assert.Contains("could not be reached", await Problem(Mailgun("US"), new Provider(0, "", new HttpRequestException(HttpRequestError.ConnectionError, "no", new SocketException()))));
        Assert.Contains("may still have been sent", await Problem(Mailgun("US"), new Provider(0, "", new TaskCanceledException())));
    }

    [Theory]
    [InlineData("Region", "Mars", "mg.example.com")]
    [InlineData("Domain", "US", "mg.example.com/../other")]
    [InlineData("Domain", "US", "localhost")]
    public void Bad_mailgun_settings_name_the_field(string field, string region, string domain) =>
        Assert.Equal(field, Assert.Throws<DomainException>(() => (Mailgun(region) with { Domain = domain }).Checked()).Field);

    private static EmailSettings Ses(string region = "ap-southeast-2") => new()
    { Method = EmailMethod.Api, Provider = EmailProvider.AmazonSes, Region = region, UserName = "test-key-id", Secret = Key, From = "Überwachung <custodia@example.com>" };

    [Theory]
    [InlineData("ap-southeast-2")]
    [InlineData("us-east-1")]
    [InlineData("eu-central-2")]
    public async Task Amazon_SES_signs_for_the_region(string region)
    {
        Environment.SetEnvironmentVariable("AWS_ENDPOINT_URL_SESV2", "https://elsewhere.invalid"); // must be ignored
        var provider = new Provider(HttpStatusCode.OK, """{"MessageId":"0100-abc"}""");
        Assert.Equal("0100-abc", await Send(Ses(region) with { ConfigurationSet = "my-set" }, provider));
        Assert.Equal((HttpMethod.Post, $"https://email.{region}.amazonaws.com/v2/email/outbound-emails"), (provider.Request.Method, provider.Request.RequestUri!.AbsoluteUri));
        var signed = provider.Request.Headers.GetValues("Authorization").Single();
        Assert.Contains($"Credential=test-key-id/{DateTime.UtcNow:yyyyMMdd}/{region}/ses/aws4_request", signed);
        Assert.DoesNotContain(Key, signed + provider.Body);
        Assert.False(provider.Request.Headers.Contains("X-Amz-Security-Token"));
        using var json = JsonDocument.Parse(provider.Body);
        var sent = json.RootElement;
        Assert.Equal(["Ann <ann@example.com>", "bob@example.com"], sent.GetProperty("Destination").GetProperty("ToAddresses").EnumerateArray().Select(a => a.GetString()!.Replace("\"", "")));
        Assert.Matches(@"^=\?utf-8\?.+\?= <custodia@example\.com>$", sent.GetProperty("FromEmailAddress").GetString());
        Assert.Equal("my-set", sent.GetProperty("ConfigurationSetName").GetString());
        var simple = sent.GetProperty("Content").GetProperty("Simple");
        Assert.Equal(("Überfällig", "Line one\nLine two"), (simple.GetProperty("Subject").GetProperty("Data").GetString(), simple.GetProperty("Body").GetProperty("Text").GetProperty("Data").GetString()));
    }

    [Fact]
    public async Task Amazon_SES_accepts_temporary_keys()
    {
        var provider = new Provider(HttpStatusCode.OK, """{"MessageId":"1"}""");
        await Send(Ses() with { UserName = "ASIATEST", Secret = EmailSettings.WithSession(Key, "session-value") }, provider);
        Assert.Equal("session-value", provider.Request.Headers.GetValues("X-Amz-Security-Token").Single());
    }

    [Theory]
    [InlineData(400, "MessageRejected", "Email address is not verified. The following identities failed the check in region AP-SOUTHEAST-2: bob@example.com", "sandbox")]
    [InlineData(400, "MailFromDomainNotVerifiedException", "", "MAIL FROM")]
    [InlineData(404, "NotFoundException", "Configuration set <my-set> does not exist.", "no configuration set called my-set in ap-southeast-2")]
    [InlineData(403, "AccessDeniedException", "User is not authorized to perform: ses:SendEmail", "needs the ses:SendEmail permission")]
    [InlineData(403, "ExpiredTokenException", "The security token included in the request is expired", "expired")]
    [InlineData(403, "UnrecognizedClientException", "The security token included in the request is invalid.", "refused the access key")]
    [InlineData(403, "InvalidSignatureException", "key-very-secret does not match", "(hidden) does not match")]
    [InlineData(400, "AccountSuspendedException", "", "stopped this account")]
    [InlineData(400, "SendingPausedException", "", "stopped this account")]
    [InlineData(400, "LimitExceededException", "", "limiting")]
    [InlineData(429, "TooManyRequestsException", "", "limiting")]
    [InlineData(500, "InternalFailure", "", "may still have been sent")]
    [InlineData(503, "ServiceUnavailable", "", "Try again later")]
    [InlineData(400, "BadRequestException", "Missing final '@domain'", "Missing final '@domain'")]
    public async Task Amazon_SES_problems_say_what_to_fix(int status, string code, string message, string expected)
    {
        var provider = new Provider((HttpStatusCode)status, JsonSerializer.Serialize(new { message }), errorType: code);
        Assert.Contains(expected, await Problem(Ses() with { ConfigurationSet = "my-set" }, provider));
        Assert.Equal(1, provider.Calls); // never sent twice
    }

    [Fact]
    public async Task Amazon_SES_that_does_not_answer_is_not_tried_again()
    {
        var slow = new Provider(HttpStatusCode.OK, "", new TaskCanceledException());
        Assert.Contains("may still have been sent", await Problem(Ses(), slow));
        var gone = new Provider(HttpStatusCode.OK, "", new HttpRequestException(HttpRequestError.NameResolutionError, "no route"));
        Assert.Contains("could not be reached", await Problem(Ses(), gone));
        Assert.Equal((1, 1), (slow.Calls, gone.Calls));
    }

    [Fact]
    public void Amazon_SES_settings_name_the_field_to_fix()
    {
        static string? Field(EmailSettings s) => Assert.Throws<DomainException>(s.Checked).Field;
        Assert.Equal("UserName", Field(Ses() with { UserName = null }));
        Assert.Equal("Secret", Field(Ses() with { Secret = null }));
        Assert.Equal("SessionToken", Field(Ses() with { UserName = "ASIATEST" }));
        Assert.Equal("Region", Field(Ses("mars-north-1")));
        Assert.Equal("ConfigurationSet", Field(Ses() with { ConfigurationSet = "a b" }));
        Assert.True((Ses() with { UserName = null, Secret = null }).Checked().UsesServerIdentity);
    }

    /// <summary>Sends requests for Amazon to a simulator instead, unchanged apart from the address.</summary>
    private sealed class Redirected(Uri to) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.RequestUri = new Uri(to, request.RequestUri!.PathAndQuery);
            return base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task Amazon_SES_simulator_accepts_only_a_verified_sender()
    {
        await using var moto = new ContainerBuilder("motoserver/moto:5.2.7").WithPortBinding(5000, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(5000).ForPath("/moto-api/"))).Build();
        await moto.StartAsync(Ct);
        var address = new Uri($"http://{moto.Hostname}:{moto.GetMappedPublicPort(5000)}");
        Assert.Contains("Verify the sender", await Problem(Ses(), new Redirected(address)));
        using var admin = new AmazonSimpleEmailServiceV2Client(new BasicAWSCredentials("test-key-id", Key), new AmazonSimpleEmailServiceV2Config { ServiceURL = address.ToString(), AuthenticationRegion = "ap-southeast-2" });
        await admin.CreateEmailIdentityAsync(new() { EmailIdentity = "custodia@example.com" }, Ct);
        Assert.NotEmpty((await Send(Ses(), new Redirected(address)))!);
        // Verified in Sydney only.
        Assert.Contains("us-east-1", await Problem(Ses("us-east-1"), new Redirected(address)));
    }
}
