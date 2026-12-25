using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MailKit.Security;

namespace Custodia.Infrastructure.Email;

[JsonConverter(typeof(JsonStringEnumConverter<EmailProvider>))]
public enum EmailProvider { Mailgun, SendGrid, AmazonSes, Postmark, Resend, Smtp2Go, Brevo, SparkPost, Mailjet, Microsoft365, GoogleWorkspace, Custom }

/// <param name="Required">Setting names as the API spells them.</param>
/// <param name="Host">The usual mail server, if there is one.</param>
/// <param name="FixedUser">A user name that is the same for everyone, so nobody is asked for it.</param>
/// <param name="Regions">When there are any, the region decides the host.</param>
/// <param name="Ports">The only ones the provider offers, from its documentation. Null allows any.</param>
public sealed record EmailRoute(EmailProvider Provider, EmailMethod Method, string[] Required, string[] Optional, string? Host = null, EmailPort[]? Ports = null, EmailRegion[]? Regions = null, string? FixedUser = null);

public sealed record EmailPort(int Port, SecureSocketOptions Security);
public sealed record EmailRegion(string Region, string Host);

/// <summary>The one list of what Custodia can send through. A route is added here only once the sender supports it.</summary>
public static partial class EmailProviders
{
    public const string Broadcast = "Broadcast", Gmail = "Gmail";
    private static readonly string[] Everywhere = ["replyTo", "to", "hour", "days"];
    // From docs.aws.amazon.com/general/latest/gr/ses.html. Several regions have the API but no SMTP.
    private static readonly string[] AmazonSmtp =
    [
        "us-east-1", "us-east-2", "us-west-1", "us-west-2", "ap-northeast-1", "ap-northeast-2", "ap-northeast-3", "ap-south-1", "ap-southeast-1", "ap-southeast-2",
        "ca-central-1", "eu-central-1", "eu-north-1", "eu-west-1", "eu-west-2", "eu-west-3", "sa-east-1", "us-gov-east-1", "us-gov-west-1",
    ];
    private static readonly string[] AmazonApiOnly =
    [
        "af-south-1", "ap-east-2", "ap-south-2", "ap-southeast-3", "ap-southeast-4", "ap-southeast-5", "ap-southeast-6", "ap-southeast-7", "ca-west-1",
        "eu-central-2", "eu-south-1", "eu-south-2", "il-central-1", "me-south-1", "mx-central-1",
    ];

    /// <summary>In the order to offer them, with each provider's recommended method first.</summary>
    public static readonly IReadOnlyList<EmailRoute> Routes =
    [
        new(EmailProvider.Mailgun, EmailMethod.Api, ["region", "domain", "secret", "from"], Everywhere,
            Regions: [new("US", "api.mailgun.net"), new("EU", "api.eu.mailgun.net"), new("AU", "api.au.mailgun.net")]),
        Regional(Hosted(EmailProvider.Mailgun, "smtp.mailgun.org", [587, 2525, 25], [465]),
            new("US", "smtp.mailgun.org"), new("EU", "smtp.eu.mailgun.org"), new("AU", "smtp.au.mailgun.org")),
        new(EmailProvider.SendGrid, EmailMethod.Api, ["region", "secret", "from"], Everywhere,
            Regions: [new("Global", "api.sendgrid.com"), new("EU", "api.eu.sendgrid.com")]),
        WithFixedUser(Regional(Hosted(EmailProvider.SendGrid, "smtp.sendgrid.net", [587, 2525, 25], [465]),
            new("Global", "smtp.sendgrid.net"), new("EU", "smtp.eu.sendgrid.net")), "apikey"),
        // Without keys, the server uses the identity its host gives it.
        new(EmailProvider.AmazonSes, EmailMethod.Api, ["region", "from"], ["userName", "secret", "sessionToken", "configurationSet", .. Everywhere],
            Regions: [.. AmazonSmtp.Concat(AmazonApiOnly).Select(r => new EmailRegion(r, $"email.{r}.amazonaws.com"))]),
        Regional(Hosted(EmailProvider.AmazonSes, "email-smtp.us-east-1.amazonaws.com", [587, 2587, 25], [465, 2465]),
            [.. AmazonSmtp.Select(r => new EmailRegion(r, $"email-smtp.{r}.amazonaws.com"))]),
        new(EmailProvider.Postmark, EmailMethod.Api, ["secret", "from"], ["stream", .. Everywhere], "api.postmarkapp.com"),
        // Not regions, but the same idea: the kind of stream decides the host. The user name is only for a stream's own access key.
        Optional(Regional(Hosted(EmailProvider.Postmark, "smtp.postmarkapp.com", [587, 2525, 25], []),
            new("Transactional", "smtp.postmarkapp.com"), new(Broadcast, "smtp-broadcasts.postmarkapp.com")), "userName", "stream"),
        new(EmailProvider.Resend, EmailMethod.Api, ["secret", "from"], Everywhere, "api.resend.com"),
        WithFixedUser(OneHost(Hosted(EmailProvider.Resend, "smtp.resend.com", [587, 2587, 25], [465, 2465])), "resend"),
        // Global uses the nearest of the others. EU2 has only servers inside the European Economic Area.
        new(EmailProvider.Smtp2Go, EmailMethod.Api, ["region", "secret", "from"], Everywhere,
            Regions: [new("Global", "api.smtp2go.com"), new("AU", "au-api.smtp2go.com"), new("EU", "eu-api.smtp2go.com"), new("EU2", "eu2-api.smtp2go.com"), new("US", "us-api.smtp2go.com")]),
        Regional(Hosted(EmailProvider.Smtp2Go, "mail.smtp2go.com", [587, 2525, 8025, 25, 80], [465, 8465, 443]),
            new("Global", "mail.smtp2go.com"), new("AU", "mail-au.smtp2go.com"), new("EU", "mail-eu.smtp2go.com"), new("EU2", "mail-eu2.smtp2go.com"), new("US", "mail-us.smtp2go.com")),
        // SMTP has its own key and login, which are not the API key.
        new(EmailProvider.Brevo, EmailMethod.Api, ["secret", "from"], Everywhere, "api.brevo.com"),
        OneHost(Hosted(EmailProvider.Brevo, "smtp-relay.brevo.com", [587, 2525], [465])),
        // SMTP only: its API runs {{ }} in a message as template code, which would change an asset's name. SMTP leaves it alone.
        WithFixedUser(Regional(Hosted(EmailProvider.SparkPost, "smtp.sparkpostmail.com", [587, 2525], []),
            new("US", "smtp.sparkpostmail.com"), new("EU", "smtp.eu.sparkpostmail.com")), "SMTP_Injection"),
        // Both use the same pair: the API key is the user name, and the secret key is the password.
        new(EmailProvider.Mailjet, EmailMethod.Api, ["userName", "secret", "from"], Everywhere, "api.mailjet.com"),
        OneHost(Hosted(EmailProvider.Mailjet, "in-v3.mailjet.com", [587, 588, 2525, 25, 80], [465])),
        new(EmailProvider.Microsoft365, EmailMethod.Microsoft365, ["tenantId", "clientId", "secret", "from"], ["useCertificate", .. Everywhere]),
        // The user name is only for a mailbox that sends as another address.
        new(EmailProvider.Microsoft365, EmailMethod.Smtp, ["tenantId", "clientId", "secret", "from"], ["useCertificate", "userName", .. Everywhere], "smtp.office365.com",
            [new(587, SecureSocketOptions.StartTls)]),
        // Not regions, but the same idea. The relay may know this server by its address alone, so the user name is optional there.
        Optional(Regional(Hosted(EmailProvider.GoogleWorkspace, "smtp-relay.gmail.com", [587, 25], [465]),
            new("Relay", "smtp-relay.gmail.com"), new(Gmail, "smtp.gmail.com")), "userName", "secret"),
        new(EmailProvider.Custom, EmailMethod.Smtp, ["host", "from"], ["port", "security", "userName", "secret", .. Everywhere]),
    ];

    private static EmailRoute Hosted(EmailProvider provider, string host, int[] startTls, int[] tls) =>
        new(provider, EmailMethod.Smtp, ["host", "userName", "secret", "from"], ["port", "security", .. Everywhere], host,
            [.. startTls.Select(p => new EmailPort(p, SecureSocketOptions.StartTls)), .. tls.Select(p => new EmailPort(p, SecureSocketOptions.SslOnConnect))]);

    private static EmailRoute Regional(EmailRoute route, params EmailRegion[] regions) =>
        route with { Required = [.. route.Required.Select(r => r == "host" ? "region" : r)], Host = null, Regions = regions };

    /// <summary>The provider has only this mail server, so nobody is asked for it.</summary>
    private static EmailRoute OneHost(EmailRoute route) => route with { Required = [.. route.Required.Where(r => r != "host")] };

    private static EmailRoute WithFixedUser(EmailRoute route, string user) => route with { Required = [.. route.Required.Where(r => r != "userName")], FixedUser = user };

    private static EmailRoute Optional(EmailRoute route, params string[] names) =>
        route with { Required = [.. route.Required.Except(names)], Optional = [.. names, .. route.Optional] };

    public static EmailRoute? Find(EmailProvider provider, EmailMethod method) => Routes.FirstOrDefault(r => r.Provider == provider && r.Method == method);

    /// <summary>For settings that name no provider. Only a label: it never changes where email goes.</summary>
    public static EmailProvider Guess(EmailMethod method, string? host) => method == EmailMethod.Microsoft365 ? EmailProvider.Microsoft365 : OwnerOf(host);

    /// <summary>The provider that runs this mail server. A provider's password may only be sent to its own servers.</summary>
    public static EmailProvider OwnerOf(string? host) => host?.ToLowerInvariant() switch
    {
        "smtp.mailgun.org" or "smtp.eu.mailgun.org" or "smtp.au.mailgun.org" => EmailProvider.Mailgun,
        "smtp.sendgrid.net" or "smtp.eu.sendgrid.net" => EmailProvider.SendGrid,
        "smtp.postmarkapp.com" or "smtp-broadcasts.postmarkapp.com" => EmailProvider.Postmark,
        "smtp.resend.com" => EmailProvider.Resend,
        "mail.smtp2go.com" or "mail-au.smtp2go.com" or "mail-eu.smtp2go.com" or "mail-eu2.smtp2go.com" or "mail-us.smtp2go.com" => EmailProvider.Smtp2Go,
        "smtp-relay.brevo.com" => EmailProvider.Brevo,
        "smtp.sparkpostmail.com" or "smtp.eu.sparkpostmail.com" => EmailProvider.SparkPost,
        "in-v3.mailjet.com" => EmailProvider.Mailjet,
        "smtp-relay.gmail.com" or "smtp.gmail.com" => EmailProvider.GoogleWorkspace,
        { } name when AmazonHost().IsMatch(name) => EmailProvider.AmazonSes,
        _ => EmailProvider.Custom,
    };

    [GeneratedRegex(@"^email-smtp(-fips)?\.[a-z0-9-]+\.(amazonaws\.com|api\.aws)\z")]
    private static partial Regex AmazonHost();
}
