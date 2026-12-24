using System.Globalization;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Microsoft365;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using MimeKit;

namespace Custodia.Infrastructure.Email;

[JsonConverter(typeof(JsonStringEnumConverter<EmailMethod>))]
public enum EmailMethod { Off, Smtp, Microsoft365 }

public sealed record EmailSettings
{
    public EmailMethod Method { get; init; }
    /// <summary>As chosen. Null when an older version or the environment set it up: see <see cref="UsedProvider"/>.</summary>
    public EmailProvider? Provider { get; init; }
    public string? Host { get; init; }
    public int Port { get; init; } = 587;
    /// <summary>StartTls (default), SslOnConnect, or None for a trusted relay on the same network.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<SecureSocketOptions>))]
    public SecureSocketOptions Security { get; init; } = SecureSocketOptions.StartTls;
    public string? UserName { get; init; }
    public string? TenantId { get; init; }
    public string? ClientId { get; init; }
    /// <summary>The SMTP password, or the Microsoft app's client secret.</summary>
    public string? Secret { get; init; }
    public string? From { get; init; }
    /// <summary>Who gets the daily reminders, separated by commas. Blank sends none.</summary>
    public string? To { get; init; }
    public int Hour { get; init; } = 7;
    public int Days { get; init; } = 14;

    [JsonIgnore] public EmailProvider? UsedProvider => Method == EmailMethod.Off ? null : Provider ?? EmailProviders.Guess(Method, Host);
    [JsonIgnore] public bool SendsReminders => Method != EmailMethod.Off && !string.IsNullOrWhiteSpace(From) && !string.IsNullOrWhiteSpace(To);

    /// <summary>A stored secret is only ever sent to the place it was entered for. Changing the server or account needs it typed again.</summary>
    public bool SameAccount(EmailSettings other) =>
        (UsedProvider, Method, Host, Port, Security, UserName, TenantId, ClientId) == (other.UsedProvider, other.Method, other.Host, other.Port, other.Security, other.UserName, other.TenantId, other.ClientId);

    /// <summary>Returns this when usable, otherwise throws with the field to fix.</summary>
    public EmailSettings Checked()
    {
        if (Method == EmailMethod.Off) return new() { Hour = Hour, Days = Days };
        if (Provider is { } provider && EmailProviders.Find(provider, Method) is null) throw new DomainException($"Custodia cannot send through {provider} that way. Choose another method.", "Method");
        if (!MailboxAddress.TryParse(From ?? "", out _)) throw new DomainException("Enter the address that Custodia sends from.", "From");
        if (!string.IsNullOrWhiteSpace(To) && (!InternetAddressList.TryParse(To, out var list) || list.Count is 0 or > 50 || list.Mailboxes.Count() != list.Count))
            throw new DomainException("Enter one or more email addresses separated by commas.", "To");
        if (Hour is < 0 or > 23) throw new DomainException("The hour must be from 0 to 23.", "Hour");
        if (Days is < 0 or > 366) throw new DomainException("The days ahead must be from 0 to 366.", "Days");
        if (Method == EmailMethod.Microsoft365)
        {
            if (!MicrosoftApp.IsDirectoryId(TenantId)) throw new DomainException("Enter the directory (tenant) ID from Entra ID.", "TenantId");
            if (!Guid.TryParse(ClientId, out _)) throw new DomainException("Enter the application (client) ID from Entra ID.", "ClientId");
            if (string.IsNullOrEmpty(Secret)) throw new DomainException("Enter the client secret.", "Secret");
            return this with { Host = null, UserName = null };
        }
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown) throw new DomainException("Enter the mail server's name, such as smtp.example.com.", "Host");
        if (Port is < 1 or > 65535) throw new DomainException("The port must be from 1 to 65535.", "Port");
        if (Provider is { } chosen && UserName is null && EmailProviders.Find(chosen, Method)!.Required.Contains("userName"))
            throw new DomainException("Enter the user name.", "UserName");
        if (UserName is not null && string.IsNullOrEmpty(Secret)) throw new DomainException("Enter the password.", "Secret");
        if (UserName is not null && Security == SecureSocketOptions.None) throw new DomainException("A password cannot be sent without encryption. Choose STARTTLS or TLS.", "Security");
        return this with { Secret = UserName is null ? null : Secret, TenantId = null, ClientId = null };
    }

    /// <summary>The server's own environment. Kept under "Reminders", as in earlier versions.</summary>
    public static EmailSettings Read(IConfiguration configuration)
    {
        var c = configuration.GetSection("Reminders");
        int Number(string key, int fallback, int max) => c[key] is not { Length: > 0 } text ? fallback
            : int.TryParse(text, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= max ? n : throw new InvalidOperationException($"Reminders:{key} must be a number from 0 to {max}.");
        string? Text(string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key];
        return new()
        {
            Method = Text("Host") is null ? EmailMethod.Off : EmailMethod.Smtp,
            Host = Text("Host"), From = Text("From"), To = Text("To"), UserName = Text("UserName"), Secret = Text("Password"),
            Port = Number("Port", 587, 65535), Hour = Number("Hour", 7, 23), Days = Number("Days", 14, 366),
            Security = Text("Security") is { } text ? Enum.Parse<SecureSocketOptions>(text, ignoreCase: true) : SecureSocketOptions.StartTls,
        };
    }

    /// <summary>Never the secret, even in a log.</summary>
    public override string ToString() => $"{UsedProvider} {Method} {Host ?? TenantId}";
}

public interface IEmailSender { Task SendAsync(EmailSettings settings, string to, string subject, string text, CancellationToken ct); }

/// <summary>Uses only the mail service the customer set up.</summary>
public sealed class EmailSender(MicrosoftGraph graph) : IEmailSender
{
    public async Task SendAsync(EmailSettings settings, string to, string subject, string text, CancellationToken ct)
    {
        if (settings.Method == EmailMethod.Off || settings.From is null) throw new IntegrationException("Email is not set up.");
        var recipients = InternetAddressList.Parse(to);
        if (settings.Method == EmailMethod.Microsoft365)
        {
            if (settings.Secret is null) throw Lost();
            await graph.SendMailAsync(new(settings.TenantId!, settings.ClientId!, settings.Secret), MailboxAddress.Parse(settings.From).Address,
                recipients.Mailboxes.Select(m => m.Address), subject, text, ct);
            return;
        }
        if (settings.UserName is not null && settings.Secret is null) throw Lost();
        var message = new MimeMessage { Subject = subject, Body = new TextPart("plain") { Text = text } };
        message.From.Add(MailboxAddress.Parse(settings.From));
        message.To.AddRange(recipients);
        using var client = new SmtpClient { Timeout = 20_000 };
        try
        {
            await client.ConnectAsync(settings.Host!, settings.Port, settings.Security, ct);
            if (settings.UserName is not null) await client.AuthenticateAsync(settings.UserName, settings.Secret!, ct);
            await client.SendAsync(new SmtpSendRequest(message), ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (AuthenticationException e) { throw new IntegrationException("The mail server refused the user name or password.", e); }
        catch (SslHandshakeException e) { throw new IntegrationException("A secure connection to the mail server could not be made. Check the port, the encryption choice and its certificate.", e); }
        catch (NotSupportedException e) { throw new IntegrationException("The mail server does not offer that kind of encryption or sign-in.", e); }
        catch (SmtpCommandException e) { throw new IntegrationException($"The mail server refused the message: {(e.Message.Length > 200 ? e.Message[..200] : e.Message)}", e); }
        catch (Exception e) when (e is SocketException or IOException or ProtocolException or TimeoutException)
        { throw new IntegrationException("The mail server could not be reached. Check its name and port.", e); }
    }

    private static IntegrationException Lost() => new("The saved email password cannot be read, because the server's encryption key has changed. Enter it again.");
}
