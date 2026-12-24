using System.Net;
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

    private sealed class Provider(HttpStatusCode status, string body, Exception? failure = null, string? id = null) : HttpMessageHandler
    {
        public HttpRequestMessage Request = null!;
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            (Request, Body) = (request, await request.Content!.ReadAsStringAsync(ct));
            if (failure is not null) throw failure;
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
            if (id is not null) response.Headers.Add("X-Message-Id", id);
            return response;
        }
    }

    private static Task<string?> Send(EmailSettings settings, HttpMessageHandler provider) =>
        new EmailSender(null!, new EmailApis(new HttpClient(provider))).SendAsync(settings.Checked(), "Ann <ann@example.com>, bob@example.com, ANN@example.com", "Überfällig", "Line one\nLine two", Ct);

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
    [InlineData(500, "<html>oops</html>", "Try again later")]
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

    [Fact]
    public async Task A_provider_that_cannot_be_reached_or_does_not_answer_is_explained()
    {
        Assert.Contains("could not be reached", await Problem(Mailgun("US"), new Provider(0, "", new HttpRequestException("no", new SocketException()))));
        Assert.Contains("may still have been sent", await Problem(Mailgun("US"), new Provider(0, "", new TaskCanceledException())));
    }

    [Theory]
    [InlineData("Region", "Mars", "mg.example.com")]
    [InlineData("Domain", "US", "mg.example.com/../other")]
    [InlineData("Domain", "US", "localhost")]
    public void Bad_mailgun_settings_name_the_field(string field, string region, string domain) =>
        Assert.Equal(field, Assert.Throws<DomainException>(() => (Mailgun(region) with { Domain = domain }).Checked()).Field);
}
