using System.Net.Http.Headers;
using System.Net.Sockets;
using Custodia.Domain.Common;
using MimeKit;

namespace Custodia.Infrastructure.Email;

public sealed record EmailAttachment(string Name, string ContentType, byte[] Content);

/// <summary>An email, whichever way it is sent. Address lists are separated by commas.</summary>
/// <param name="Bcc">These people get it without the others knowing.</param>
/// <param name="Html">Sent as well as the text. Microsoft Graph takes only one, and then uses this.</param>
public sealed record EmailMessage(string To, string Subject, string Text, string? Cc = null, string? Bcc = null, string? Html = null, IReadOnlyList<EmailAttachment>? Attachments = null);

/// <summary>A message with its addresses read. Nobody is listed twice, because some providers refuse that.</summary>
public sealed record Outgoing(MailboxAddress From, MailboxAddress? ReplyTo, IReadOnlyList<MailboxAddress> To, IReadOnlyList<MailboxAddress> Cc, IReadOnlyList<MailboxAddress> Bcc,
    string Subject, string Text, string? Html, IReadOnlyList<EmailAttachment> Attachments)
{
    public static Outgoing Read(EmailSettings settings, EmailMessage message)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<MailboxAddress> People(string? list) => string.IsNullOrWhiteSpace(list) ? [] : [.. InternetAddressList.Parse(list).Mailboxes.Where(m => seen.Add(m.Address))];
        try
        {
            return new(MailboxAddress.Parse(settings.From!), settings.ReplyTo is null ? null : MailboxAddress.Parse(settings.ReplyTo), People(message.To), People(message.Cc), People(message.Bcc),
                message.Subject, message.Text, message.Html, message.Attachments ?? []);
        }
        catch (ParseException e) { throw new IntegrationException("An email address in the email settings is not valid.", e); }
    }
}

/// <summary>Decides what a failed request to a provider means for sending it again.</summary>
public static class Delivery
{
    /// <summary>For an answer that is an error. After any other server error, nobody can say whether the email went out.</summary>
    public static Failure Of(int status) => status is 420 or 429 or 503 ? Failure.Temporary : status is 408 or >= 500 ? Failure.Unknown : Failure.Refused;

    /// <summary>For no answer. Only a connection that was never made is certain not to have sent anything.</summary>
    public static Failure Of(Exception? e) => e switch
    {
        // A connection that breaks later has an IOException in between, so only a bare socket error proves that it was never made.
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError, InnerException: SocketException } => Failure.Temporary,
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError } => Failure.Temporary,
        { InnerException: { } inner } and not HttpRequestException => Of(inner),
        _ => Failure.Unknown,
    };

    public static TimeSpan? Wait(HttpResponseHeaders headers) => headers.RetryAfter switch
    {
        { Delta: { } delay } => delay,
        { Date: { } date } when date > DateTimeOffset.UtcNow => date - DateTimeOffset.UtcNow,
        _ => null,
    };
}
