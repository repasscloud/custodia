using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using Custodia.Infrastructure.Microsoft365;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>Microsoft 365 over Graph and SMTP, against an imitation that gives each service its own token, as Microsoft does.</summary>
public sealed class MicrosoftEmailTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Password = "the-client-secret", Tenant = "contoso.example.com", Client = "11111111-2222-3333-4444-555555555555", Mailbox = "custodia@example.com";

    private sealed class Entra(X509Certificate2? registered = null) : HttpMessageHandler
    {
        public readonly List<Dictionary<string, string>> Asked = [];
        public readonly List<string> Sent = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            static HttpResponseMessage Reply(int status, object? body) => new((HttpStatusCode)status) { Content = new StringContent(body is null ? "" : JsonSerializer.Serialize(body)) };
            if (request.RequestUri!.Host == "login.microsoftonline.com")
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct)).ToDictionary(p => p.Key, p => p.Value.ToString());
                Asked.Add(form);
                if (form.TryGetValue("client_assertion", out var assertion) ? !Proves(assertion, request.RequestUri.AbsoluteUri) : form["client_secret"] != Password)
                    return Reply(401, new { error = "invalid_client", error_description = "AADSTS700027: The certificate used to sign the client assertion is not registered on application." });
                return Reply(200, new { access_token = "token for " + form["scope"] });
            }
            if (request.Headers.Authorization?.Parameter != "token for https://graph.microsoft.com/.default") return Reply(401, new { error = new { code = "InvalidAuthenticationToken" } });
            if (!request.RequestUri.AbsolutePath.StartsWith($"/v1.0/users/{Uri.EscapeDataString(Mailbox)}/", StringComparison.Ordinal)) return Reply(403, new { error = new { code = "ErrorAccessDenied" } });
            Sent.Add(await request.Content!.ReadAsStringAsync(ct));
            return Reply(202, null);
        }

        private bool Proves(string assertion, string address)
        {
            var parts = assertion.Split('.');
            using var header = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[0]));
            using var claims = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]));
            string Claim(string name) => claims.RootElement.GetProperty(name).GetString()!;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var key = registered!.GetRSAPublicKey()!;
            return key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), WebEncoders.Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
                && header.RootElement.GetProperty("alg").GetString() == "PS256" && header.RootElement.GetProperty("x5t#S256").GetString() == WebEncoders.Base64UrlEncode(registered!.GetCertHash(HashAlgorithmName.SHA256))
                && (Claim("aud"), Claim("iss"), Claim("sub")) == (address, Client, Client) && claims.RootElement.GetProperty("nbf").GetInt64() <= now && claims.RootElement.GetProperty("exp").GetInt64() is var end && end > now && end <= now + 600;
        }
    }

    private static EmailSettings Graph(string from = Mailbox) => new() { Method = EmailMethod.Microsoft365, Provider = EmailProvider.Microsoft365, TenantId = Tenant, ClientId = Client, Secret = Password, From = from };
    private static EmailSettings Smtp => (Graph() with { Method = EmailMethod.Smtp }).Checked();

    private static async Task Send(EmailSettings settings, HttpMessageHandler microsoft, string? certificate = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Microsoft:CertificatePath", certificate), new("Microsoft:CertificatePassword", "pfx-password")]).Build();
        await new EmailSender(new MicrosoftGraph(new HttpClient(microsoft), configuration), null!) { TestCertificate = (_, _, _, _) => true }.SendAsync(settings, new("ann@example.com", "Subject here", "Body here"), Ct);
    }

    private static async Task<string> Problem(EmailSettings settings, HttpMessageHandler microsoft, string? certificate = null)
    {
        var message = (await Assert.ThrowsAsync<IntegrationException>(() => Send(settings, microsoft, certificate))).Message;
        Assert.DoesNotContain(Password, message);
        return message;
    }

    /// <summary>What Exchange does: only its own token works, and only for a mailbox the app was given.</summary>
    private static string Exchange(string line)
    {
        var sent = Encoding.UTF8.GetString(Convert.FromBase64String(line.Split(' ')[2]));
        return line.StartsWith("AUTH XOAUTH2 ", StringComparison.Ordinal) && sent == $"user={Mailbox}\u0001auth=Bearer token for https://outlook.office365.com/.default\u0001\u0001"
            ? "235 2.7.0 Authentication successful" : "535 5.7.3 Authentication unsuccessful";
    }

    [Fact]
    public async Task Graph_sends_only_as_the_mailbox_the_app_was_given()
    {
        var entra = new Entra();
        await Send(Graph(), entra);
        Assert.Contains("ann@example.com", Assert.Single(entra.Sent));
        Assert.Contains("ErrorAccessDenied", await Problem(Graph("boss@example.com"), entra));
    }

    [Fact]
    public async Task Smtp_signs_in_with_a_token_made_for_Exchange()
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, auth: Exchange);
        var entra = new Entra();
        await Send(Smtp with { Host = "localhost", Port = server.Port }, entra);
        Assert.Equal("https://outlook.office365.com/.default", Assert.Single(entra.Asked)["scope"]);
        var received = await server.Received;
        Assert.Contains("Subject here", received);
        Assert.True(received.IndexOf("(encrypted)", StringComparison.Ordinal) < received.IndexOf("AUTH", StringComparison.Ordinal));
        Assert.DoesNotContain(Password, received);
    }

    [Theory]
    [InlineData("454 4.7.0 Temporary authentication failure", Failure.Temporary)]
    [InlineData("535 5.7.3 Authentication unsuccessful", Failure.Refused)]
    public async Task A_busy_sign_in_can_be_tried_again(string auth, Failure expected)
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, auth: _ => auth);
        Assert.Equal(expected, (await Assert.ThrowsAsync<IntegrationException>(() => Send(Smtp with { Host = "localhost", Port = server.Port }, new Entra()))).Failure);
    }

    [Fact]
    public async Task Each_email_gets_a_new_token()
    {
        using var certificate = MailServer.NewCertificate();
        var entra = new Entra();
        for (var i = 1; i <= 2; i++)
        {
            using var server = new MailServer(certificate, auth: Exchange);
            await Send(Smtp with { Host = "localhost", Port = server.Port }, entra);
            Assert.Equal(i, entra.Asked.Count);
        }
    }

    [Theory]
    [InlineData("535 5.7.139 Authentication unsuccessful, SmtpClientAuthentication is disabled for the Tenant.", "250 ok", "turned off")]
    [InlineData("535 5.7.139 Authentication unsuccessful, SmtpClientAuthentication is disabled for the Mailbox.", "250 ok", "turned off")]
    [InlineData("535 5.7.3 Authentication unsuccessful", "250 ok", "has access to that mailbox")]
    [InlineData("235 ok", "554 5.2.252 SendAsDenied; not allowed to send as", "does not let custodia@example.com send as")]
    [InlineData("235 ok", "550 5.7.60 SMTP; Client does not have permissions to send as this sender", "does not let custodia@example.com send as")]
    public async Task Smtp_problems_say_what_to_fix(string auth, string sender, string expected)
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, auth: _ => auth, sender: sender);
        Assert.Contains(expected, await Problem(Smtp with { Host = "localhost", Port = server.Port }, new Entra()));
    }

    [Fact]
    public async Task Another_mailbox_is_refused()
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, auth: Exchange);
        Assert.Contains("boss@example.com", await Problem(Smtp with { UserName = "boss@example.com", Host = "localhost", Port = server.Port }, new Entra()));
    }

    [Fact]
    public async Task Without_encryption_no_token_is_sent()
    {
        using var server = new MailServer(auth: Exchange);
        await Problem(Smtp with { Host = "localhost", Port = server.Port }, new Entra());
        Assert.DoesNotContain("AUTH", await server.Received);
        Assert.Contains("STARTTLS", await Problem(Smtp with { Security = MailKit.Security.SecureSocketOptions.None }, new Entra()));
    }

    [Fact]
    public void Smtp_always_goes_to_Microsoft()
    {
        var settings = (Smtp with { Host = "evil.example.com" }).Checked();
        Assert.Equal(("smtp.office365.com", 587, MailKit.Security.SecureSocketOptions.StartTls, Mailbox), (settings.Host, settings.Port, settings.Security, settings.LoginName));
        Assert.Equal("Port", Assert.Throws<DomainException>(() => (Smtp with { Port = 465 }).Checked()).Field);
        Assert.Equal("Security", Assert.Throws<DomainException>(() => (Smtp with { Security = MailKit.Security.SecureSocketOptions.None }).Checked()).Field);
    }

    [Theory]
    [InlineData(".pem")]
    [InlineData(".pfx")]
    public async Task The_servers_certificate_works_instead_of_a_secret(string kind)
    {
        using var key = RSA.Create(2048);
        X509Certificate2 Make(int days) => new CertificateRequest("CN=custodia", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-9), DateTimeOffset.UtcNow.AddDays(days));
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + kind);
        void Save(X509Certificate2 made)
        {
            if (kind == ".pem") File.WriteAllText(file, made.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem());
            else File.WriteAllBytes(file, made.Export(X509ContentType.Pfx, "pfx-password"));
        }
        try
        {
            using var certificate = Make(1);
            Save(certificate);
            var entra = new Entra(certificate);
            var settings = Graph() with { Secret = null, UseCertificate = true };
            await Send(settings.Checked(), entra, file);
            Assert.Single(entra.Sent);
            Assert.False(entra.Asked[0].ContainsKey("client_secret"));
            using var other = Make(2);
            Assert.Contains("refused the server's certificate", await Problem(settings, new Entra(other), file));

            using var expired = Make(-1);
            Save(expired);
            Assert.Contains("expired on", await Problem(settings, entra, file));
            File.WriteAllText(file, "not a certificate");
            Assert.Contains("could not be read", await Problem(settings, entra, file));
            Assert.Contains("no Microsoft certificate", await Problem(settings, entra));
        }
        finally { File.Delete(file); }
    }
}
