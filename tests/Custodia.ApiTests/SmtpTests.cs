using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using MailKit.Security;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>Sending over real connections, and the settings that are refused before one is made.</summary>
public sealed class SmtpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EmailSettings To(MailServer server, SecureSocketOptions security, string? user = "someone") => new()
    {
        Method = EmailMethod.Smtp, Provider = EmailProvider.Custom, Host = "localhost", Port = server.Port, Security = security, From = "custodia@example.com",
        UserName = user, Secret = user is null ? null : "the-password",
    };

    private static Task Send(EmailSettings settings, bool trusted = false) =>
        new EmailSender(null!, null!) { TestCertificate = trusted ? (_, _, _, _) => true : null }.SendAsync(settings, new("a@example.com", "Subject here", "Body here"), Ct);

    private static async Task<string> Refused(EmailSettings settings) => (await Assert.ThrowsAsync<IntegrationException>(() => Send(settings))).Message;

    [Theory]
    [InlineData(SecureSocketOptions.StartTls)]
    [InlineData(SecureSocketOptions.SslOnConnect)]
    public async Task The_password_and_message_are_sent_only_once_encrypted(SecureSocketOptions security)
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, security == SecureSocketOptions.SslOnConnect);
        await Send(To(server, security), trusted: true);
        var text = await server.Received;
        var encrypted = text.IndexOf("(encrypted)", StringComparison.Ordinal);
        Assert.True(encrypted >= 0);
        foreach (var part in new[] { "AUTH", "MAIL FROM", "RCPT TO", "Body here" }) Assert.True(text.IndexOf(part, StringComparison.Ordinal) > encrypted, part);
    }

    [Theory]
    [InlineData(SecureSocketOptions.StartTls)]
    [InlineData(SecureSocketOptions.SslOnConnect)]
    public async Task An_untrusted_certificate_stops_everything(SecureSocketOptions security)
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate, security == SecureSocketOptions.SslOnConnect);
        Assert.Contains("secure connection", await Refused(To(server, security)));
        NothingSent(await server.Received);
    }

    [Theory]
    [InlineData(SslPolicyErrors.None, X509ChainStatusFlags.NoError, true)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.RevocationStatusUnknown, true)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation, true)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.Revoked, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.NotTimeValid, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.UntrustedRoot, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.PartialChain, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NoError, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.RevocationStatusUnknown, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.RevocationStatusUnknown, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, X509ChainStatusFlags.NoError, false)]
    public void Only_an_unanswered_revocation_check_is_let_through(SslPolicyErrors errors, X509ChainStatusFlags problems, bool expected) =>
        Assert.Equal(expected, EmailSender.IsTrusted(errors, Enum.GetValues<X509ChainStatusFlags>().Where(f => f != 0 && problems.HasFlag(f))));

    [Fact]
    public async Task A_server_without_encryption_gets_nothing()
    {
        using var server = new MailServer();
        Assert.Contains("does not offer", await Refused(To(server, SecureSocketOptions.StartTls)));
        NothingSent(await server.Received);
    }

    private static void NothingSent(string text) => Assert.All(new[] { "AUTH", "MAIL FROM", "Body here" }, part => Assert.DoesNotContain(part, text));

    [Theory]
    [InlineData(SecureSocketOptions.None, "without encryption")]
    [InlineData(SecureSocketOptions.Auto, "must be StartTls")]
    [InlineData(SecureSocketOptions.StartTlsWhenAvailable, "must be StartTls")]
    public async Task Settings_that_could_expose_a_password_are_refused_wherever_they_came_from(SecureSocketOptions security, string why)
    {
        using var server = new MailServer();
        Assert.Contains(why, await Refused(To(server, security) with { Provider = null }));
    }

    [Fact]
    public async Task Postmark_gets_its_token_as_user_and_password_and_the_stream_as_a_header()
    {
        using var certificate = MailServer.NewCertificate();
        using var server = new MailServer(certificate);
        await Send(To(server, SecureSocketOptions.StartTls, user: null) with { Provider = EmailProvider.Postmark, Secret = "the-token", Stream = "asset-reminders" }, trusted: true);
        var text = await server.Received;
        Assert.Contains("AUTH PLAIN " + Convert.ToBase64String("\0the-token\0the-token"u8), text);
        Assert.Contains("X-PM-Message-Stream: asset-reminders", text);
    }

    [Fact]
    public async Task A_relay_on_this_network_needs_no_encryption_or_password()
    {
        using var server = new MailServer();
        await Send(To(server, SecureSocketOptions.None, user: null));
        Assert.Contains("Body here", await server.Received);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.168.1.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("192.169.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Private_addresses_are_recognised(string address, bool expected) => Assert.Equal(expected, EmailSender.IsPrivate(IPAddress.Parse(address)));

    private static EmailSettings Hosted(EmailProvider provider, string host, int port, SecureSocketOptions security) => new()
    {
        Method = EmailMethod.Smtp, Provider = provider, Host = host, Port = port, Security = security, From = "custodia@example.com", UserName = "someone", Secret = "the-password",
        Region = host.Split('.') is ["smtp", "eu" or "au", ..] parts ? parts[1] : provider switch { EmailProvider.SendGrid or EmailProvider.Smtp2Go => "Global", EmailProvider.GoogleWorkspace => host.Contains("relay") ? "Relay" : "Gmail", EmailProvider.AmazonSes => host.Split('.')[1], EmailProvider.Postmark => host.Contains("broadcasts") ? "Broadcast" : "Transactional", _ => "US" },
    };

    [Theory]
    [InlineData(EmailProvider.Mailgun, "smtp.eu.mailgun.org", 2525, SecureSocketOptions.StartTls)]
    [InlineData(EmailProvider.Mailgun, "smtp.au.mailgun.org", 465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailProvider.SendGrid, "smtp.eu.sendgrid.net", 587, SecureSocketOptions.StartTls)]
    [InlineData(EmailProvider.AmazonSes, "email-smtp.ap-southeast-2.amazonaws.com", 2587, SecureSocketOptions.StartTls)]
    [InlineData(EmailProvider.AmazonSes, "email-smtp.eu-west-1.amazonaws.com", 2465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailProvider.Custom, "email-smtp-fips.us-east-1.amazonaws.com", 587, SecureSocketOptions.StartTls)]
    [InlineData(EmailProvider.Resend, "smtp.resend.com", 2465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailProvider.Brevo, "smtp-relay.brevo.com", 465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailProvider.GoogleWorkspace, "smtp.gmail.com", 465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailProvider.Mailjet, "in-v3.mailjet.com", 588, SecureSocketOptions.StartTls)]
    [InlineData(EmailProvider.SparkPost, "smtp.sparkpostmail.com", 2525, SecureSocketOptions.StartTls)]
    [InlineData(EmailProvider.Smtp2Go, "mail.smtp2go.com", 443, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailProvider.Postmark, "smtp-broadcasts.postmarkapp.com", 2525, SecureSocketOptions.StartTls)]
    public void What_the_provider_documents_is_accepted(EmailProvider provider, string host, int port, SecureSocketOptions security) => Hosted(provider, host, port, security).Checked();

    [Theory]
    [InlineData(EmailProvider.Postmark, "smtp.postmarkapp.com", 465, SecureSocketOptions.SslOnConnect, "Port")]
    [InlineData(EmailProvider.Mailgun, "smtp.mailgun.org", 2587, SecureSocketOptions.StartTls, "Port")]
    [InlineData(EmailProvider.AmazonSes, "email-smtp.ap-southeast-2.amazonaws.com", 2525, SecureSocketOptions.StartTls, "Port")]
    [InlineData(EmailProvider.Resend, "smtp.resend.com", 2525, SecureSocketOptions.StartTls, "Port")]
    [InlineData(EmailProvider.Brevo, "smtp-relay.brevo.com", 25, SecureSocketOptions.StartTls, "Port")]
    [InlineData(EmailProvider.GoogleWorkspace, "smtp-relay.gmail.com", 2525, SecureSocketOptions.StartTls, "Port")]
    [InlineData(EmailProvider.Mailjet, "in-v3.mailjet.com", 8025, SecureSocketOptions.StartTls, "Port")]
    [InlineData(EmailProvider.SparkPost, "smtp.sparkpostmail.com", 465, SecureSocketOptions.SslOnConnect, "Port")]
    [InlineData(EmailProvider.Smtp2Go, "mail.smtp2go.com", 465, SecureSocketOptions.StartTls, "Security")]
    [InlineData(EmailProvider.SendGrid, "smtp.sendgrid.net", 465, SecureSocketOptions.StartTls, "Security")]
    [InlineData(EmailProvider.SendGrid, "smtp.sendgrid.net", 587, SecureSocketOptions.None, "Security")]
    [InlineData(EmailProvider.AmazonSes, "email-smtp.ap-southeast-4.amazonaws.com", 587, SecureSocketOptions.StartTls, "Region")] // Melbourne has the API only
    [InlineData(EmailProvider.AmazonSes, "email-smtp.x.amazonaws.com.example.com", 587, SecureSocketOptions.StartTls, "Region")]
    public void Anything_else_is_refused_and_names_the_field(EmailProvider provider, string host, int port, SecureSocketOptions security, string field) =>
        Assert.Equal(field, Assert.Throws<DomainException>(() => Hosted(provider, host, port, security).Checked()).Field);

    [Fact]
    public void With_regions_a_host_from_the_client_is_ignored() =>
        Assert.Equal("smtp.mailgun.org", Hosted(EmailProvider.Mailgun, "evil.example.com", 587, SecureSocketOptions.StartTls).Checked().Host);

    [Fact]
    public void SparkPost_sends_by_SMTP_only_and_fills_in_the_user_name()
    {
        var mail = (Hosted(EmailProvider.SparkPost, "evil.example.com", 587, SecureSocketOptions.StartTls) with { Region = "EU" }).Checked();
        Assert.Equal(("smtp.eu.sparkpostmail.com", "SMTP_Injection"), (mail.Host, mail.UserName));
        Assert.Throws<DomainException>(() => (mail with { Method = EmailMethod.Api }).Checked());
    }

    [Fact]
    public void Googles_relay_may_need_no_password_but_Gmail_does()
    {
        var relay = Hosted(EmailProvider.GoogleWorkspace, "smtp-relay.gmail.com", 587, SecureSocketOptions.StartTls) with { UserName = null, Secret = null };
        Assert.Equal(("smtp-relay.gmail.com", null), (relay.Checked().Host, relay.Checked().LoginName));
        Assert.Equal("Security", Assert.Throws<DomainException>(() => (relay with { Security = SecureSocketOptions.None }).Checked()).Field); // still encrypted
        var gmail = relay with { Region = "Gmail" };
        Assert.Equal("UserName", Assert.Throws<DomainException>(() => gmail.Checked()).Field);
        Assert.Equal("Secret", Assert.Throws<DomainException>(() => (gmail with { UserName = "a@example.com" }).Checked()).Field);
    }

    [Fact]
    public void An_AWS_secret_is_not_taken_for_an_SMTP_password()
    {
        var ses = Hosted(EmailProvider.AmazonSes, "email-smtp.ap-southeast-2.amazonaws.com", 587, SecureSocketOptions.StartTls);
        Assert.Equal("Secret", Assert.Throws<DomainException>(() => (ses with { Secret = new string('a', 40) }).Checked()).Field);
        Assert.Equal("email-smtp.ap-southeast-2.amazonaws.com", (ses with { Secret = new string('B', 44) }).Checked().Host);
    }

    [Fact]
    public void An_upgrade_does_not_refuse_settings_saved_before() =>
        (Hosted(EmailProvider.Postmark, "smtp.postmarkapp.com", 465, SecureSocketOptions.SslOnConnect) with { Provider = null }).Checked();
}
