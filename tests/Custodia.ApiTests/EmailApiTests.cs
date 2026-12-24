using System.Net;
using System.Net.Sockets;
using System.Text;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>What is sent to each provider's web API, and what its answers mean. No real provider is contacted.</summary>
public sealed class EmailApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Key = "key-very-secret";

    private sealed class Provider(HttpStatusCode status, string body, Exception? failure = null) : HttpMessageHandler
    {
        public HttpRequestMessage Request = null!;
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            (Request, Body) = (request, await request.Content!.ReadAsStringAsync(ct));
            if (failure is not null) throw failure;
            return new(status) { Content = new StringContent(body, Encoding.UTF8) };
        }
    }

    private static Task<string?> Send(EmailSettings settings, HttpMessageHandler provider) =>
        new EmailSender(null!, new EmailApis(new HttpClient(provider))).SendAsync(settings.Checked(), "Ann <ann@example.com>, bob@example.com", "Überfällig", "Line one\nLine two", Ct);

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
