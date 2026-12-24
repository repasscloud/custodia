using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Custodia.Infrastructure.Email;

[JsonConverter(typeof(JsonStringEnumConverter<EmailProvider>))]
public enum EmailProvider { Mailgun, SendGrid, AmazonSes, Postmark, Microsoft365, Custom }

/// <param name="Required">Setting names as the API spells them.</param>
/// <param name="Host">The usual mail server, if there is one.</param>
public sealed record EmailRoute(EmailProvider Provider, EmailMethod Method, string[] Required, string[] Optional, string? Host = null);

/// <summary>The one list of what Custodia can send through. A route is added here only once the sender supports it.</summary>
public static partial class EmailProviders
{
    private static readonly string[] Everywhere = ["to", "hour", "days"];

    /// <summary>In the order to offer them, with each provider's recommended method first.</summary>
    public static readonly IReadOnlyList<EmailRoute> Routes =
    [
        Hosted(EmailProvider.Mailgun, "smtp.mailgun.org"),
        Hosted(EmailProvider.SendGrid, "smtp.sendgrid.net"),
        Hosted(EmailProvider.AmazonSes, "email-smtp.us-east-1.amazonaws.com"),
        Hosted(EmailProvider.Postmark, "smtp.postmarkapp.com"),
        new(EmailProvider.Microsoft365, EmailMethod.Microsoft365, ["tenantId", "clientId", "secret", "from"], Everywhere),
        new(EmailProvider.Custom, EmailMethod.Smtp, ["host", "from"], ["port", "security", "userName", "secret", .. Everywhere]),
    ];

    private static EmailRoute Hosted(EmailProvider provider, string host) =>
        new(provider, EmailMethod.Smtp, ["host", "userName", "secret", "from"], ["port", "security", .. Everywhere], host);

    public static EmailRoute? Find(EmailProvider provider, EmailMethod method) => Routes.FirstOrDefault(r => r.Provider == provider && r.Method == method);

    /// <summary>For settings that name no provider. Only a label: it never changes where email goes.</summary>
    public static EmailProvider Guess(EmailMethod method, string? host) => method == EmailMethod.Microsoft365 ? EmailProvider.Microsoft365 : host?.ToLowerInvariant() switch
    {
        "smtp.mailgun.org" or "smtp.eu.mailgun.org" or "smtp.au.mailgun.org" => EmailProvider.Mailgun,
        "smtp.sendgrid.net" => EmailProvider.SendGrid,
        "smtp.postmarkapp.com" => EmailProvider.Postmark,
        { } name when AmazonHost().IsMatch(name) => EmailProvider.AmazonSes,
        _ => EmailProvider.Custom,
    };

    [GeneratedRegex(@"^email-smtp\.[a-z0-9-]+\.amazonaws\.com\z")]
    private static partial Regex AmazonHost();
}
