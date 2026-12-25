using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Microsoft365;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using MimeKit;
using MimeKit.Utils;

namespace Custodia.Infrastructure.Email;

[JsonConverter(typeof(JsonStringEnumConverter<EmailMethod>))]
public enum EmailMethod { Off, Smtp, Microsoft365, Api }

public sealed partial record EmailSettings
{
    public EmailMethod Method { get; init; }
    /// <summary>As chosen. Null when an older version or the environment set it up: see <see cref="UsedProvider"/>.</summary>
    public EmailProvider? Provider { get; init; }
    public string? Host { get; init; }
    /// <summary>Where the account is, for providers with regions. It decides the host.</summary>
    public string? Region { get; init; }
    /// <summary>Mailgun's sending domain.</summary>
    public string? Domain { get; init; }
    /// <summary>Postmark's message stream. Null is its usual one, for transactional email.</summary>
    public string? Stream { get; init; }
    /// <summary>Amazon SES's configuration set, if one is used.</summary>
    public string? ConfigurationSet { get; init; }
    public int Port { get; init; } = 587;
    /// <summary>StartTls (default), SslOnConnect, or None for a trusted relay on the same network.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<SecureSocketOptions>))]
    public SecureSocketOptions Security { get; init; } = SecureSocketOptions.StartTls;
    /// <summary>The SMTP user name, or the access key ID for Amazon SES's API.</summary>
    public string? UserName { get; init; }
    public string? TenantId { get; init; }
    public string? ClientId { get; init; }
    /// <summary>For Microsoft 365: sign in with the server's certificate instead of a client secret.</summary>
    public bool UseCertificate { get; init; }
    /// <summary>The SMTP password, the provider's API key, or the Microsoft app's client secret. For temporary Amazon keys see <see cref="WithSession"/>.</summary>
    public string? Secret { get; init; }
    public string? From { get; init; }
    /// <summary>Where answers go, if not to the sender.</summary>
    public string? ReplyTo { get; init; }
    /// <summary>Who gets the daily reminders, separated by commas. Blank sends none.</summary>
    public string? To { get; init; }
    public int Hour { get; init; } = 7;
    public int Days { get; init; } = 14;

    [JsonIgnore] public EmailProvider? UsedProvider => Method == EmailMethod.Off ? null : Provider ?? EmailProviders.Guess(Method, Host);
    [JsonIgnore] public bool SendsReminders => Method != EmailMethod.Off && !string.IsNullOrWhiteSpace(From) && !string.IsNullOrWhiteSpace(To);

    /// <summary>A stored secret is only ever sent to the place it was entered for. Changing the server or account needs it typed again.</summary>
    public bool SameAccount(EmailSettings other) =>
        (UsedProvider, Method, Host?.ToLowerInvariant(), Port, Security, UserName, TenantId, ClientId, Domain)
        == (other.UsedProvider, other.Method, other.Host?.ToLowerInvariant(), other.Port, other.Security, other.UserName, other.TenantId, other.ClientId, other.Domain);

    /// <summary>Postmark's one token is both user name and password. A user name is not kept secret, so it is left out and filled in when sending.</summary>
    public EmailSettings WithoutTokenAsUser() => Method == EmailMethod.Smtp && UsedProvider == EmailProvider.Postmark && UserName is not null && UserName == Secret ? this with { UserName = null } : this;
    [JsonIgnore] public string? LoginName => UserName ?? (Method != EmailMethod.Smtp ? null : UsedProvider == EmailProvider.Postmark ? Secret
        : Provider == EmailProvider.Microsoft365 && MailboxAddress.TryParse(From ?? "", out var from) ? from.Address : null);

    /// <summary>Amazon SES through its API, as the identity the server's host gives it, such as an instance role.</summary>
    [JsonIgnore] public bool UsesServerIdentity => Method == EmailMethod.Api && Provider == EmailProvider.AmazonSes && UserName is null;

    /// <summary>Temporary Amazon keys have a second secret. Both are kept in <see cref="Secret"/>, on two lines, so that both are encrypted.</summary>
    public static string WithSession(string secret, string session) => $"{secret}\n{session}";
    /// <summary>One secret, or two for temporary Amazon keys.</summary>
    [JsonIgnore] public string[] Secrets => Secret?.Split('\n', 2) ?? [];

    /// <summary>Fills in the host for the chosen region, and keeps only what this method uses.</summary>
    public EmailSettings WithHost() => WithoutTokenAsUser().Placed();

    private EmailSettings Placed()
    {
        if (Provider is not { } provider || EmailProviders.Find(provider, Method) is not { } route) return this with { Region = null, Domain = null, Stream = null, ConfigurationSet = null, UseCertificate = false };
        // Settings saved before a provider had regions only name the host.
        var place = route.Regions?.FirstOrDefault(r => Region is null ? string.Equals(r.Host, Host, StringComparison.OrdinalIgnoreCase) : string.Equals(r.Region, Region, StringComparison.OrdinalIgnoreCase));
        var settings = this with { Host = route.Regions is not null ? place?.Host : route.Required.Contains("host") ? Host : route.Host, Region = place?.Region, Domain = route.Required.Contains("domain") ? Domain : null, UserName = route.FixedUser ?? UserName,
            Stream = route.Optional.Contains("stream") ? Stream : null, ConfigurationSet = route.Optional.Contains("configurationSet") ? ConfigurationSet : null, UseCertificate = route.Optional.Contains("useCertificate") && UseCertificate };
        return Method == EmailMethod.Api ? settings with { UserName = route.Required.Contains("userName") || route.Optional.Contains("userName") ? UserName : null, TenantId = null, ClientId = null, Port = 587, Security = SecureSocketOptions.StartTls } : settings;
    }

    /// <summary>Returns this when usable, otherwise throws with the field to fix.</summary>
    public EmailSettings Checked() => WithHost().Validated();

    private EmailSettings Validated()
    {
        if (Method == EmailMethod.Off) return new() { Hour = Hour, Days = Days };
        if (Provider is { } provider && EmailProviders.Find(provider, Method) is null) throw new DomainException($"Custodia cannot send through {provider} that way. Choose another method.", "Method");
        if (!MailboxAddress.TryParse(From ?? "", out _)) throw new DomainException("Enter the address that Custodia sends from.", "From");
        if (!string.IsNullOrWhiteSpace(To) && (!InternetAddressList.TryParse(To, out var list) || list.Count is 0 or > 50 || list.Mailboxes.Count() != list.Count))
            throw new DomainException("Enter one or more email addresses separated by commas.", "To");
        if (ReplyTo is not null && !MailboxAddress.TryParse(ReplyTo, out _)) throw new DomainException("Enter one email address for replies.", "ReplyTo");
        if (Hour is < 0 or > 23) throw new DomainException("The hour must be from 0 to 23.", "Hour");
        if (Days is < 0 or > 366) throw new DomainException("The days ahead must be from 0 to 366.", "Days");
        if (Method == EmailMethod.Microsoft365 || Provider == EmailProvider.Microsoft365)
        {
            if (!MicrosoftApp.IsDirectoryId(TenantId)) throw new DomainException("Enter the directory (tenant) ID from Entra ID.", "TenantId");
            if (!Guid.TryParse(ClientId, out _)) throw new DomainException("Enter the application (client) ID from Entra ID.", "ClientId");
            if (string.IsNullOrEmpty(Secret) && !UseCertificate) throw new DomainException("Enter the client secret.", "Secret");
            if (Method == EmailMethod.Microsoft365) return this with { Host = null, UserName = null, Secret = UseCertificate ? null : Secret };
            if (UserName is not null && !MailboxAddress.TryParse(UserName, out _)) throw new DomainException("Enter the address of the mailbox that signs in, or leave it out.", "UserName");
        }
        if (Provider is { } regional && EmailProviders.Find(regional, Method)!.Regions is { } regions && Region is null)
            throw new DomainException($"Choose the region: {string.Join(", ", regions.Select(r => r.Region))}.", "Region");
        if (Stream is not null && !StreamId().IsMatch(Stream)) throw new DomainException("Enter the message stream's ID, such as outbound.", "Stream");
        if (!string.IsNullOrWhiteSpace(To) && (Region == EmailProviders.Broadcast || Stream == "broadcast"))
            throw new DomainException("Daily reminders need a transactional stream. Postmark keeps broadcast streams for bulk email.", "To");
        if (Method == EmailMethod.Api)
        {
            if (Provider is null) throw new DomainException("Choose the email provider.", "Provider");
            if (EmailProviders.Find(Provider.Value, Method)!.Required.Contains("domain") && (Domain?.Contains('.') != true || Uri.CheckHostName(Domain) != UriHostNameType.Dns))
                throw new DomainException("Enter the sending domain, such as mg.example.com.", "Domain");
            if (ConfigurationSet is not null && !SetName().IsMatch(ConfigurationSet)) throw new DomainException("Enter the configuration set's name: letters, numbers, hyphens and underscores.", "ConfigurationSet");
            if (Provider == EmailProvider.AmazonSes)
            {
                if (UserName is null) return string.IsNullOrEmpty(Secret) ? this : throw new DomainException("Enter the access key ID, or leave out the secret to use the server's own identity.", "UserName");
                if (string.IsNullOrEmpty(Secret)) throw new DomainException("Enter the secret access key.", "Secret");
                if (UserName.StartsWith("ASIA", StringComparison.Ordinal) && Secrets.Length < 2) throw new DomainException("This is a temporary key. Enter its session token too.", "SessionToken");
                return this;
            }
            if (Provider == EmailProvider.Mailjet && UserName is null) throw new DomainException("Enter the API key.", "UserName");
            if (string.IsNullOrEmpty(Secret)) throw new DomainException(Provider == EmailProvider.Mailjet ? "Enter the secret key." : "Enter the API key.", "Secret");
            return this;
        }
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown) throw new DomainException("Enter the mail server's name, such as smtp.example.com.", "Host");
        if (Port is < 1 or > 65535) throw new DomainException("The port must be from 1 to 65535.", "Port");
        if (Provider is { } chosen && UserName is null && EmailProviders.Find(chosen, Method)!.Required.Contains("userName"))
            throw new DomainException("Enter the user name.", "UserName");
        if (Provider == EmailProvider.GoogleWorkspace && Region == EmailProviders.Gmail && UserName is null)
            throw new DomainException("Enter the Google account that sends, and its app password.", "UserName");
        // Settings from before providers are left as they are, so an upgrade never stops email that works.
        if (Provider is { } hosted && EmailProviders.Find(hosted, Method)!.Ports is { } ports)
        {
            if (hosted != EmailProvider.Microsoft365 && EmailProviders.OwnerOf(Host) != hosted) throw new DomainException($"{Host} is not one of {hosted}'s mail servers. Correct it, or choose another mail server.", "Host");
            if (ports.FirstOrDefault(p => p.Port == Port) is not { } port)
                throw new DomainException($"{hosted} accepts only these ports: {string.Join(", ", ports.Select(p => p.Port))}.", "Port");
            if (port.Security != Security)
                throw new DomainException($"Port {Port} needs {(port.Security == SecureSocketOptions.StartTls ? "STARTTLS" : "TLS from the start")}.", "Security");
        }
        if (Provider == EmailProvider.Microsoft365) return this with { Secret = UseCertificate ? null : Secret };
        if ((UserName is not null || Provider == EmailProvider.Postmark) && string.IsNullOrEmpty(Secret)) throw new DomainException("Enter the password.", "Secret");
        if (Provider == EmailProvider.AmazonSes && AwsSecret().IsMatch(Secret!))
            throw new DomainException("This looks like an AWS secret access key. Enter the SMTP password that Amazon SES made for this region.", "Secret");
        if (LoginName is not null && Security == SecureSocketOptions.None) throw new DomainException("A password cannot be sent without encryption. Choose STARTTLS or TLS.", "Security");
        return this with { Secret = LoginName is null ? null : Secret, TenantId = null, ClientId = null };
    }

    /// <summary>The server's own environment. Kept under "Reminders", as in earlier versions.</summary>
    public static EmailSettings Read(IConfiguration configuration)
    {
        var c = configuration.GetSection("Reminders");
        int Number(string key, int fallback, int max) => c[key] is not { Length: > 0 } text ? fallback
            : int.TryParse(text, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= max ? n : throw new InvalidOperationException($"Reminders:{key} must be a number from 0 to {max}.");
        string? Text(string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key];
        return new EmailSettings
        {
            Method = Text("Host") is null ? EmailMethod.Off : EmailMethod.Smtp,
            Host = Text("Host"), From = Text("From"), ReplyTo = Text("ReplyTo"), To = Text("To"), UserName = Text("UserName"), Secret = Text("Password"),
            Port = Number("Port", 587, 65535), Hour = Number("Hour", 7, 23), Days = Number("Days", 14, 366),
            Security = Text("Security") is { } text ? Enum.Parse<SecureSocketOptions>(text, ignoreCase: true) : SecureSocketOptions.StartTls,
        }.WithoutTokenAsUser();
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,50}\z")] private static partial Regex StreamId();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")] private static partial Regex SetName();
    /// <summary>AWS secrets have 40 characters. The SMTP passwords made from them have 44.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9/+]{40}\z")] private static partial Regex AwsSecret();

    /// <summary>Never the secret, even in a log.</summary>
    public override string ToString() => $"{UsedProvider} {Method} {Host ?? TenantId}";
}

public interface IEmailSender
{
    /// <returns>The provider's ID for the message, if it gave one.</returns>
    Task<string?> SendAsync(EmailSettings settings, EmailMessage message, CancellationToken ct);
}

/// <summary>Uses only the mail service the customer set up.</summary>
public sealed class EmailSender(MicrosoftGraph graph, EmailApis apis) : IEmailSender
{
    /// <summary>For tests only, whose mail server has its own certificate. Otherwise null, and nothing can turn the check off.</summary>
    internal RemoteCertificateValidationCallback? TestCertificate { get; init; }
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(20);

    public async Task<string?> SendAsync(EmailSettings settings, EmailMessage message, CancellationToken ct)
    {
        if (settings.Method == EmailMethod.Off || settings.From is null) throw new IntegrationException("Email is not set up.");
        var mail = Outgoing.Read(settings, message);
        if (settings.Method == EmailMethod.Microsoft365)
        {
            if (settings.Secret is null && !settings.UseCertificate) throw Lost();
            await graph.SendMailAsync(new(settings.TenantId!, settings.ClientId!, settings.Secret), mail, ct);
            return null; // Microsoft gives none
        }
        if (settings.Method == EmailMethod.Api)
        {
            if (settings.Secret is null && !settings.UsesServerIdentity) throw Lost();
            return await apis.SendAsync(settings, mail, ct);
        }
        var microsoft = settings.Provider == EmailProvider.Microsoft365;
        if ((settings.UserName is not null || microsoft || settings.UsedProvider == EmailProvider.Postmark) && settings.Secret is null && !settings.UseCertificate) throw Lost();
        if (microsoft && settings.Security != SecureSocketOptions.StartTls) throw new IntegrationException("Microsoft 365 needs STARTTLS.");
        // Checked here as well, because the environment is not checked when it is read.
        if (settings.Security is not (SecureSocketOptions.StartTls or SecureSocketOptions.SslOnConnect or SecureSocketOptions.None))
            throw new IntegrationException("Encryption must be StartTls, SslOnConnect or None. The others could send email unencrypted without saying so.");
        if (settings is { Security: SecureSocketOptions.None, LoginName: not null }) throw new IntegrationException("A password cannot be sent without encryption. Choose STARTTLS or TLS.");
        var body = new BodyBuilder { TextBody = mail.Text, HtmlBody = mail.Html };
        foreach (var file in mail.Attachments) body.Attachments.Add(file.Name, file.Content, ContentType.Parse(file.ContentType));
        var mime = new MimeMessage { Subject = mail.Subject, Body = body.ToMessageBody() };
        // Otherwise the ID holds this computer's own name, for every recipient to see.
        mime.MessageId = MimeUtils.GenerateMessageId(mail.From.Domain);
        mime.From.Add(mail.From);
        if (mail.ReplyTo is not null) mime.ReplyTo.Add(mail.ReplyTo);
        mime.To.AddRange(mail.To);
        mime.Cc.AddRange(mail.Cc);
        mime.Bcc.AddRange(mail.Bcc); // only for the server: the library leaves it out of what people get
        if (settings.Stream is not null) mime.Headers.Add("X-PM-Message-Stream", settings.Stream);
        var token = microsoft ? await graph.SmtpTokenAsync(new(settings.TenantId!, settings.ClientId!, settings.Secret), ct) : null;
        using var client = new SmtpClient { Timeout = (int)Patience.TotalMilliseconds };
        // From here on, silence no longer means that nothing was sent.
        var submitting = false;
        client.ServerCertificateValidationCallback = TestCertificate ?? ((_, _, chain, errors) => IsTrusted(errors, (chain?.ChainStatus ?? []).Select(s => s.Status)));
        try
        {
            if (settings.Security == SecureSocketOptions.None) await client.ConnectAsync(await OpenAsync(settings, ct), settings.Host!, settings.Port, settings.Security, ct);
            else await client.ConnectAsync(settings.Host!, settings.Port, settings.Security, ct);
            if (token is not null) await client.AuthenticateAsync(new SaslMechanismOAuth2(settings.LoginName!, token), ct);
            else if (settings.LoginName is { } user) await client.AuthenticateAsync(user, settings.Secret!, ct);
            submitting = true;
            await client.SendAsync(new SmtpSendRequest(mime), ct);
            // The email is accepted. A problem while saying goodbye must not look like a failure, or it would be sent again.
            try { await client.DisconnectAsync(true, CancellationToken.None); }
            catch (Exception e) when (e is SocketException or IOException or ProtocolException or CommandException or TimeoutException or OperationCanceledException) { }
            return mime.MessageId;
        }
        // The server's code is only certain to be at the start of the message: for a token, the library gives no inner exception.
        catch (AuthenticationException e) when (e.Message is ['4', >= '0' and <= '9', >= '0' and <= '9', ':', ..])
        { throw new IntegrationException("The mail server could not check the sign-in just now. Try again later.", e, Failure.Temporary); }
        catch (AuthenticationException e) when (microsoft)
        {
            throw new IntegrationException(e.Message.Contains("SmtpClientAuthentication is disabled", StringComparison.OrdinalIgnoreCase)
                ? "Authenticated SMTP is turned off for this mailbox or organisation. Sending with Microsoft Graph works without it. Otherwise an Exchange administrator can turn it on for this one mailbox."
                : $"Microsoft refused the app for the mailbox {settings.LoginName}. Check that the app has the SMTP.SendAsApp permission, is registered in Exchange and has access to that mailbox.", e);
        }
        catch (SmtpCommandException e) when (microsoft && (e.Message.Contains("SendAsDenied", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("5.7.60", StringComparison.Ordinal)))
        { throw new IntegrationException($"Microsoft does not let {settings.LoginName} send as {settings.From}. Use that mailbox's own address, or give it Send As permission.", e); }
        catch (AuthenticationException e) { throw new IntegrationException("The mail server refused the user name or password.", e); }
        catch (SslHandshakeException e) { throw new IntegrationException("A secure connection to the mail server could not be made. Check the port, the encryption choice and its certificate.", e); }
        catch (NotSupportedException e) { throw new IntegrationException("The mail server does not offer that kind of encryption or sign-in.", e); }
        catch (SmtpCommandException e) { throw new IntegrationException($"The mail server refused the message: {(e.Message.Length > 200 ? e.Message[..200] : e.Message)}", e, (int)e.StatusCode is >= 400 and < 500 ? Failure.Temporary : Failure.Refused); }
        catch (Exception e) when (submitting && (e is SocketException or IOException or ProtocolException or TimeoutException))
        { throw new IntegrationException("The connection to the mail server was lost. The email may still have been sent.", e, Failure.Unknown); }
        catch (Exception e) when (e is SocketException or IOException or ProtocolException or TimeoutException)
        { throw new IntegrationException("The mail server could not be reached. Check its name and port.", e, Failure.Temporary); }
    }

    /// <summary>Without encryption, the address really connected to must be private. Checking the name alone would not do: it can lead elsewhere next time.</summary>
    private static async Task<Socket> OpenAsync(EmailSettings settings, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(settings.Host!, settings.Port, limit.Token);
            // Settings from before providers, and the environment, may keep a relay that this rule would stop.
            if (settings.Provider is not null && !IsPrivate((socket.RemoteEndPoint as IPEndPoint)?.Address))
                throw new IntegrationException("Email without encryption is only allowed to a mail server on a private network. Choose STARTTLS or TLS.");
            return socket;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { socket.Dispose(); throw new TimeoutException(); }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>
    /// The system must trust the certificate. One thing is let through: not being able to ask whether it was revoked. A customer's own authority often
    /// has nowhere to ask, and firewalls block the question. One that is known to be revoked is still refused.
    /// </summary>
    internal static bool IsTrusted(SslPolicyErrors errors, IEnumerable<X509ChainStatusFlags> problems) => errors == SslPolicyErrors.None
        || (errors == SslPolicyErrors.RemoteCertificateChainErrors && problems.Aggregate(X509ChainStatusFlags.NoError, (all, one) => all | one) is var found
            && found != X509ChainStatusFlags.NoError && (found & ~(X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) == 0);

    internal static bool IsPrivate(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and < 128);
    }

    private static IntegrationException Lost() => new("The saved email password cannot be read, because the server's encryption key has changed. Enter it again.");
}
