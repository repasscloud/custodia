using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Microsoft365;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>What every way of sending has in common: all parts of a message arrive, and a failure says whether the email may have gone out.</summary>
public sealed class DeliveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly EmailMessage Full = new("ann@example.com", "Subject here", "Plain words", "carl@example.com", "Secret Bob <bob@example.com>, ANN@example.com", "<p>Rich words</p>",
        [new("list.csv", "text/csv", "tag,name"u8.ToArray())]);

    /// <summary>Signs in to Microsoft, then answers everything else as told.</summary>
    private sealed class Web(int status = 200, string body = """{"id":"1","MessageId":"1","MessageID":"1","ErrorCode":0,"data":{"succeeded":1,"failed":0,"failures":[],"email_id":"1"},"messageId":"1","Messages":[{"Status":"success","To":[{"MessageID":1}]}]}""", Exception? failure = null, int? wait = null) : HttpMessageHandler
    {
        public string Body = "";
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "login.microsoftonline.com") return new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"tok"}""") };
            Calls++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            if (failure is not null) throw failure;
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (wait is { } seconds) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            return response;
        }
    }

    private static readonly EmailSettings Base = new() { Method = EmailMethod.Api, Secret = "key", From = "Custodia <custodia@example.com>", ReplyTo = "help@example.com" };

    private static EmailSettings Settings(string provider) => (provider switch
    {
        "Mailgun" => Base with { Provider = EmailProvider.Mailgun, Region = "US", Domain = "mg.example.com" },
        "SendGrid" => Base with { Provider = EmailProvider.SendGrid, Region = "Global" },
        "Resend" => Base with { Provider = EmailProvider.Resend },
        "Mailjet" => Base with { Provider = EmailProvider.Mailjet, UserName = "public" },
        "Brevo" => Base with { Provider = EmailProvider.Brevo },
        "Smtp2Go" => Base with { Provider = EmailProvider.Smtp2Go, Region = "AU" },
        "Postmark" => Base with { Provider = EmailProvider.Postmark },
        "AmazonSes" => Base with { Provider = EmailProvider.AmazonSes, Region = "us-east-1", UserName = "test-key-id" },
        _ => Base with { Provider = EmailProvider.Microsoft365, Method = EmailMethod.Microsoft365, TenantId = "contoso.example.com", ClientId = "11111111-2222-3333-4444-555555555555" },
    }).Checked();

    private static Task<string?> Send(string provider, Web web, EmailMessage? message = null)
    {
        var http = new HttpClient(web);
        return new EmailSender(new MicrosoftGraph(http, new ConfigurationBuilder().Build()), new EmailApis(http)).SendAsync(Settings(provider), message ?? Full, Ct);
    }

    /// <summary>The answer that each provider gives when it takes a message.</summary>
    private static Web Accepts(string provider) => new(provider is "SendGrid" or "Microsoft365" ? 202 : 200);

    [Fact]
    public async Task Mailgun_gets_every_part()
    {
        var web = Accepts("Mailgun");
        await Send("Mailgun", web);
        foreach (var (name, value) in new[] { ("to", "ann@example.com"), ("cc", "carl@example.com"), ("bcc", "bob@example.com"), ("h:Reply-To", "help@example.com"), ("text", "Plain words"), ("html", "<p>Rich words</p>") })
            Assert.Matches($"name=\"{name}\"\r\n\r\n[^\r]*{value}", web.Body);
        Assert.Matches("filename=\"?list.csv\"?[^\r]*\r\n(.+\r\n)*\r\ntag,name|text/csv(.|\r|\n)*list.csv(.|\r|\n)*tag,name", web.Body);
        Assert.DoesNotContain("ANN@", web.Body); // already listed
    }

    [Theory]
    [InlineData("SendGrid", "personalizations.0.cc.0.email", "personalizations.0.bcc.0.email", "reply_to.email", "content.1.value", "attachments.0.content")]
    [InlineData("Postmark", "Cc", "Bcc", "ReplyTo", "HtmlBody", "Attachments.0.Content")]
    [InlineData("Resend", "cc.0", "bcc.0", "reply_to", "html", "attachments.0.content")]
    [InlineData("Mailjet", "Messages.0.Cc.0.Email", "Messages.0.Bcc.0.Email", "Messages.0.ReplyTo.Email", "Messages.0.HTMLPart", "Messages.0.Attachments.0.Base64Content")]
    [InlineData("Brevo", "cc.0.email", "bcc.0.email", "replyTo.email", "htmlContent", "attachment.0.content")]
    [InlineData("Smtp2Go", "cc.0", "bcc.0", "custom_headers.0.value", "html_body", "attachments.0.fileblob")]
    [InlineData("AmazonSes", "Destination.CcAddresses.0", "Destination.BccAddresses.0", "ReplyToAddresses.0", "Content.Simple.Body.Html.Data", "Content.Simple.Attachments.0.RawContent")]
    [InlineData("Microsoft365", "message.ccRecipients.0.emailAddress.address", "message.bccRecipients.0.emailAddress.address", "message.replyTo.0.emailAddress.address", "message.body.content", "message.attachments.0.contentBytes")]
    public async Task Other_apis_get_every_part(string provider, string cc, string bcc, string replyTo, string html, string file)
    {
        var web = Accepts(provider);
        await Send(provider, web);
        using var json = JsonDocument.Parse(web.Body);
        string At(string path) => path.Split('.').Aggregate(json.RootElement, (at, step) => int.TryParse(step, out var i) ? at[i] : at.GetProperty(step)).GetString()!;
        Assert.Contains("carl@example.com", At(cc));
        Assert.Contains("bob@example.com", At(bcc));
        Assert.Contains("help@example.com", At(replyTo));
        Assert.Equal("<p>Rich words</p>", At(html));
        Assert.Equal("tag,name", Encoding.UTF8.GetString(Convert.FromBase64String(At(file))));
        Assert.DoesNotContain("ANN@", web.Body);

        // The parts that are not used are left out, because some providers refuse empty ones.
        web = Accepts(provider);
        await Send(provider, web, new("ann@example.com", "Hi", "Text"));
        Assert.DoesNotContain("null", web.Body);
        if (provider != "Microsoft365") Assert.DoesNotContain("[]", web.Body);
    }

    // From the real list, so a provider added there is tested here or fails.
    public static TheoryData<string> Apis => [.. EmailProviders.Routes.Where(r => r.Method != EmailMethod.Smtp).Select(r => r.Provider.ToString())];
    public static TheoryData<EmailProvider> SmtpProviders => [.. EmailProviders.Routes.Where(r => r.Method == EmailMethod.Smtp).Select(r => r.Provider)];

    [Theory, MemberData(nameof(SmtpProviders))]
    public async Task Every_mail_server_gets_the_right_sign_in_over_an_encrypted_connection(EmailProvider provider)
    {
        var route = EmailProviders.Find(provider, EmailMethod.Smtp)!;
        var plain = Base with { Provider = provider, Method = EmailMethod.Smtp, Secret = "p", UserName = "someone@example.com", Host = "mail.example.com", TenantId = "contoso.example.com", ClientId = "11111111-2222-3333-4444-555555555555" };
        var (user, secret) = provider switch { EmailProvider.SendGrid => ("apikey", "p"), EmailProvider.Resend => ("resend", "p"), EmailProvider.SparkPost => ("SMTP_Injection", "p"), _ => ("someone@example.com", "p") };
        foreach (var region in route.Regions ?? [new("", route.Host ?? "mail.example.com")])
            foreach (var port in route.Ports ?? [new(587, SecureSocketOptions.StartTls), new(465, SecureSocketOptions.SslOnConnect)])
            {
                var settings = (plain with { Region = region.Region, Port = port.Port, Security = port.Security }).Checked();
                Assert.Equal((region.Host, port.Port, port.Security), (settings.Host, settings.Port, settings.Security));
            }
        foreach (var security in (route.Ports ?? [new(0, SecureSocketOptions.StartTls), new(0, SecureSocketOptions.SslOnConnect)]).Select(p => p.Security).Distinct())
        {
            string? signIn = null;
            using var certificate = MailServer.NewCertificate();
            using var server = new MailServer(certificate, security == SecureSocketOptions.SslOnConnect, auth: line => { signIn = line; return "235 ok"; });
            // Checked first, then sent to this computer in place of the real server.
            var port = route.Ports?.First(p => p.Security == security).Port ?? 587;
            var settings = (plain with { Region = route.Regions?[0].Region, Port = port, Security = security }).Checked() with { Host = "localhost", Port = server.Port };
            var http = new HttpClient(new Web());
            await new EmailSender(new MicrosoftGraph(http, new ConfigurationBuilder().Build()), null!) { TestCertificate = (_, _, _, _) => true }.SendAsync(settings, Full, Ct);
            Assert.Equal(provider == EmailProvider.Microsoft365 ? "AUTH XOAUTH2 " + Encode("user=someone@example.com\u0001auth=Bearer tok\u0001\u0001") : "AUTH PLAIN " + Encode($"\0{user}\0{secret}"), signIn);
            var received = await server.Received;
            Assert.True(received.IndexOf("(encrypted)", StringComparison.Ordinal) is var at && at >= 0 && at < received.IndexOf("AUTH", StringComparison.Ordinal));
            Assert.Contains("Plain words", received);
        }
        static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    }

    [Theory, MemberData(nameof(Apis))]
    public async Task Every_api_says_whether_a_failed_email_may_have_gone_out(string provider)
    {
        async Task<IntegrationException> Fails(Web web)
        {
            var e = await Assert.ThrowsAsync<IntegrationException>(() => Send(provider, web));
            Assert.Equal(1, web.Calls); // never sent again, and never another way
            Assert.Equal(e.Failure == Failure.Unknown, e.Message.Contains("may still have been sent"));
            return e;
        }
        foreach (var (status, failure) in new[] { (400, Failure.Refused), (401, Failure.Refused), (403, Failure.Refused), (429, Failure.Temporary), (503, Failure.Temporary), (500, Failure.Unknown), (502, Failure.Unknown), (504, Failure.Unknown) })
            Assert.Equal((status, failure), (status, (await Fails(new Web(status, "{}"))).Failure));
        if (provider != "AmazonSes") Assert.Equal(TimeSpan.FromSeconds(90), (await Fails(new Web(429, "{}", wait: 90))).RetryAfter); // Amazon sends none

        foreach (var never in new[] { HttpRequestError.NameResolutionError, HttpRequestError.ConnectionError, HttpRequestError.SecureConnectionError })
            Assert.Equal(Failure.Temporary, (await Fails(new Web(failure: new HttpRequestException(never, "x", new SocketException())))).Failure);
        foreach (var maybe in new Exception[] { new TaskCanceledException(), new HttpRequestException(HttpRequestError.ResponseEnded, "x"), new HttpRequestException("reset", new IOException()), new HttpRequestException(HttpRequestError.ConnectionError, "reset", new IOException("x", new SocketException())) })
            Assert.Equal(Failure.Unknown, (await Fails(new Web(failure: maybe))).Failure);
    }

    [Theory]
    [InlineData("nobody there", Failure.Temporary)]
    [InlineData("no such name", Failure.Temporary)]
    [InlineData("reset", Failure.Unknown)] // after it had the whole request
    [InlineData("closed", Failure.Unknown)]
    [InlineData("reset in the answer", Failure.Unknown)]
    public async Task Real_connections_that_fail_are_understood(string what, Failure expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        if (what == "nobody there") listener.Stop();
        var server = what.StartsWith("no", StringComparison.Ordinal) ? Task.CompletedTask : Task.Run(async () =>
        {
            using var client = await listener.AcceptSocketAsync(Ct);
            var (text, buffer) = ("", new byte[4096]);
            while (!text.Contains("the whole email", StringComparison.Ordinal)) text += Encoding.UTF8.GetString(buffer, 0, await client.ReceiveAsync(buffer, Ct));
            if (what == "reset in the answer") await client.SendAsync("HTTP/1.1 202 Accepted\r\nContent-Length: 10\r\n\r\nab"u8.ToArray(), Ct);
            if (what == "closed") client.Shutdown(SocketShutdown.Both);
            else client.LingerState = new(true, 0); // closing now resets the connection
        }, Ct);
        using var http = new HttpClient();
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => http.PostAsync(what == "no such name" ? "http://nothing.invalid/" : address, new StringContent("the whole email"), Ct));
        await server;
        Assert.Equal(expected, Delivery.Of(e));
    }

    [Fact]
    public async Task A_problem_signing_in_to_Microsoft_never_means_that_an_email_went_out()
    {
        foreach (var (handler, failure) in new (HttpMessageHandler, Failure)[] { (new SignIn(500), Failure.Temporary), (new SignIn(429), Failure.Temporary), (new SignIn(401), Failure.Refused), (new SignIn(0), Failure.Temporary) })
        {
            var e = await Assert.ThrowsAsync<IntegrationException>(() => new EmailSender(new MicrosoftGraph(new HttpClient(handler), new ConfigurationBuilder().Build()), null!).SendAsync(Settings("Microsoft365"), Full, Ct));
            Assert.Equal(failure, e.Failure);
        }
    }

    private sealed class SignIn(int status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            status == 0 ? throw new TaskCanceledException() : Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("{}") });
    }

    private static Task<string?> Smtp(MailServer server, EmailMessage? message = null, string? user = null) =>
        new EmailSender(null!, null!) { Patience = TimeSpan.FromSeconds(2), TestCertificate = (_, _, _, _) => true }.SendAsync(new EmailSettings
        {
            Method = EmailMethod.Smtp, Provider = EmailProvider.Custom, Host = "127.0.0.1", Port = server.Port, Security = user is null ? SecureSocketOptions.None : SecureSocketOptions.StartTls,
            UserName = user, Secret = user is null ? null : "p", From = "Custodia <custodia@example.com>", ReplyTo = "help@example.com",
        }, message ?? Full, Ct);

    [Fact]
    public async Task A_mail_server_gets_every_part_and_nobody_else_sees_the_hidden_people()
    {
        using var server = new MailServer();
        var id = await Smtp(server);
        var text = await server.Received;
        foreach (var part in new[] { "RCPT TO:<ann@example.com>", "RCPT TO:<carl@example.com>", "RCPT TO:<bob@example.com>", "To: ann@example.com", "Cc: carl@example.com", "Reply-To: help@example.com", "Plain words", "<p>Rich words</p>", "list.csv", id! })
            Assert.Contains(part, text);
        Assert.EndsWith("@example.com", id);
        Assert.DoesNotContain(Environment.MachineName + ">", text);
        var letter = text[text.IndexOf("DATA", StringComparison.Ordinal)..];
        Assert.DoesNotContain("bob@", letter);
        Assert.DoesNotContain("Bcc", letter, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("250 ok", "silence", Failure.Unknown)] // accepted or not, nobody knows
    [InlineData("250 ok", "drop", Failure.Unknown)]
    [InlineData("250 ok", "451 try later", Failure.Temporary)]
    [InlineData("250 ok", "554 spam", Failure.Refused)]
    [InlineData("421 too busy", "250 ok", Failure.Temporary)]
    [InlineData("550 not you", "250 ok", Failure.Refused)]
    public async Task A_mail_server_says_whether_a_failed_email_may_have_gone_out(string sender, string accepted, Failure expected)
    {
        using var server = new MailServer(sender: sender, accepted: accepted);
        var e = await Assert.ThrowsAsync<IntegrationException>(() => Smtp(server));
        Assert.Equal(expected, e.Failure);
        Assert.Equal(expected == Failure.Unknown, e.Message.Contains("may still have been sent"));
    }

    [Theory]
    [InlineData("454 4.7.0 Temporary authentication failure", Failure.Temporary)]
    [InlineData("535 5.7.8 Bad password", Failure.Refused)]
    public async Task A_busy_sign_in_is_not_a_wrong_password(string answer, Failure expected)
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, auth: _ => answer);
        Assert.Equal(expected, (await Assert.ThrowsAsync<IntegrationException>(() => Smtp(server, user: "someone"))).Failure);
    }

    [Fact]
    public async Task An_accepted_email_stays_accepted_when_the_goodbye_fails()
    {
        using var server = new MailServer(rude: true);
        Assert.NotEmpty((await Smtp(server))!);
    }

    [Fact]
    public async Task A_mail_server_that_is_not_there_can_be_tried_again()
    {
        var server = new MailServer();
        server.Dispose();
        Assert.Equal(Failure.Temporary, (await Assert.ThrowsAsync<IntegrationException>(() => Smtp(server))).Failure);
    }
}
