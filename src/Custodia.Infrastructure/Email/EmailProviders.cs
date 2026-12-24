using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MailKit.Security;

namespace Custodia.Infrastructure.Email;

[JsonConverter(typeof(JsonStringEnumConverter<EmailProvider>))]
public enum EmailProvider { Mailgun, SendGrid, AmazonSes, Postmark, Microsoft365, Custom }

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
    public const string Broadcast = "Broadcast";
    private static readonly string[] Everywhere = ["to", "hour", "days"];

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
        Hosted(EmailProvider.AmazonSes, "email-smtp.us-east-1.amazonaws.com", [587, 2587, 25], [465, 2465]),
        new(EmailProvider.Postmark, EmailMethod.Api, ["secret", "from"], ["stream", .. Everywhere], "api.postmarkapp.com"),
        // Not regions, but the same idea: the kind of stream decides the host. The user name is only for a stream's own access key.
        Optional(Regional(Hosted(EmailProvider.Postmark, "smtp.postmarkapp.com", [587, 2525, 25], []),
            new("Transactional", "smtp.postmarkapp.com"), new(Broadcast, "smtp-broadcasts.postmarkapp.com")), "userName", "stream"),
        new(EmailProvider.Microsoft365, EmailMethod.Microsoft365, ["tenantId", "clientId", "secret", "from"], Everywhere),
        new(EmailProvider.Custom, EmailMethod.Smtp, ["host", "from"], ["port", "security", "userName", "secret", .. Everywhere]),
    ];

    private static EmailRoute Hosted(EmailProvider provider, string host, int[] startTls, int[] tls) =>
        new(provider, EmailMethod.Smtp, ["host", "userName", "secret", "from"], ["port", "security", .. Everywhere], host,
            [.. startTls.Select(p => new EmailPort(p, SecureSocketOptions.StartTls)), .. tls.Select(p => new EmailPort(p, SecureSocketOptions.SslOnConnect))]);

    private static EmailRoute Regional(EmailRoute route, params EmailRegion[] regions) =>
        route with { Required = [.. route.Required.Select(r => r == "host" ? "region" : r)], Host = null, Regions = regions };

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
        { } name when AmazonHost().IsMatch(name) => EmailProvider.AmazonSes,
        _ => EmailProvider.Custom,
    };

    [GeneratedRegex(@"^email-smtp(-fips)?\.[a-z0-9-]+\.(amazonaws\.com|api\.aws)\z")]
    private static partial Regex AmazonHost();
}
