using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Custodia.Domain.Common;
using MimeKit;

namespace Custodia.Infrastructure.Email;

/// <summary>Sends through a provider's own web API, over HTTPS only. The host always comes from the approved list.</summary>
public sealed class EmailApis(HttpClient http)
{
    /// <returns>The provider's ID for the message, if it gave one.</returns>
    public Task<string?> SendAsync(EmailSettings settings, Outgoing mail, CancellationToken ct) => settings.Provider switch
    {
        EmailProvider.Mailgun => MailgunAsync(settings, mail, ct),
        EmailProvider.SendGrid => SendGridAsync(settings, mail, ct),
        EmailProvider.Postmark => PostmarkAsync(settings, mail, ct),
        EmailProvider.Resend => ResendAsync(settings, mail, ct),
        EmailProvider.Smtp2Go => Smtp2GoAsync(settings, mail, ct),
        EmailProvider.Brevo => BrevoAsync(settings, mail, ct),
        EmailProvider.Mailjet => MailjetAsync(settings, mail, ct),
        EmailProvider.AmazonSes => AmazonAsync(settings, mail, ct),
        _ => throw new IntegrationException("Email is not set up."),
    };

    private async Task<string?> MailgunAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        void Add(string name, string value)
        {
            var part = new StringContent(value, Encoding.UTF8);
            part.Headers.ContentType = null; // a plain field, not a file
            form.Add(part, $"\"{name}\"");
        }
        Add("from", settings.From!);
        foreach (var (field, people) in new[] { ("to", mail.To), ("cc", mail.Cc), ("bcc", mail.Bcc) })
            foreach (var address in people) Add(field, address.ToString());
        if (mail.ReplyTo is not null) Add("h:Reply-To", mail.ReplyTo.ToString());
        Add("subject", mail.Subject);
        Add("text", mail.Text);
        if (mail.Html is not null) Add("html", mail.Html);
        foreach (var file in mail.Attachments)
        {
            var part = new ByteArrayContent(file.Content);
            part.Headers.ContentType = MediaTypeHeaderValue.Parse(file.ContentType);
            form.Add(part, "attachment", file.Name);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3/{Uri.EscapeDataString(settings.Domain!)}/messages") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"api:{settings.Secret}")));
        var (status, body, headers) = await Exchange("Mailgun", request, ct);
        if (status == HttpStatusCode.OK) return Text(body, "id");
        var said = Said(Text(body, "message"), settings);
        throw new IntegrationException((int)status switch
        {
            401 or 403 => $"Mailgun refused the sending key. Check the key, and that the {settings.Region} region is where your domain is.{said}",
            404 => $"Mailgun does not know the domain {settings.Domain} in the {settings.Region} region. Check both.{said}",
            420 or 429 => "Mailgun is limiting how much you send. Try again later.",
            >= 500 => Trouble("Mailgun", (int)status),
            _ => $"Mailgun refused the message ({(int)status}).{said}",
        }, null, Delivery.Of((int)status), Delivery.Wait(headers));
    }

    private async Task<string?> SendGridAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        static object Person(MailboxAddress m) => string.IsNullOrEmpty(m.Name) ? new { email = m.Address } : new { email = m.Address, name = m.Name };
        static IEnumerable<object>? People(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : list.Select(Person);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3/mail/send")
        {
            Content = JsonContent.Create(new
            {
                // It refuses empty lists, so those are left out.
                personalizations = new[] { new { to = People(mail.To), cc = People(mail.Cc), bcc = People(mail.Bcc) } },
                from = Person(mail.From), reply_to = mail.ReplyTo is null ? null : Person(mail.ReplyTo), subject = mail.Subject,
                content = mail.Html is null ? new[] { new { type = "text/plain", value = mail.Text } } : [new { type = "text/plain", value = mail.Text }, new { type = "text/html", value = mail.Html }],
                attachments = mail.Attachments.Count == 0 ? null : mail.Attachments.Select(f => new { content = f.Content, type = f.ContentType, filename = f.Name }),
            }, options: NoBlanks),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Secret);
        var (status, body, headers) = await Exchange("SendGrid", request, ct);
        if (status == HttpStatusCode.Accepted) return headers.TryGetValues("X-Message-Id", out var ids) ? ids.FirstOrDefault() : null;
        var said = Said(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            ? string.Join(" ", errors.EnumerateArray().Select(e => Text(e, "message"))) : null, settings);
        throw new IntegrationException((int)status switch
        {
            401 => $"SendGrid refused the API key. Check the key and the region.{said}",
            403 => $"SendGrid did not allow this. Check that the key has Mail Send access and that the sender address or its domain is verified.{said}",
            413 => "SendGrid says the message is too large.",
            429 => "SendGrid is limiting how much you send. Try again later.",
            >= 500 => Trouble("SendGrid", (int)status),
            _ => $"SendGrid refused the message ({(int)status}).{said}",
        }, null, Delivery.Of((int)status), Delivery.Wait(headers));
    }

    private async Task<string?> PostmarkAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        static string? List(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : string.Join(", ", list);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/email")
        {
            Content = JsonContent.Create(new
            {
                From = settings.From, To = List(mail.To), Cc = List(mail.Cc), Bcc = List(mail.Bcc), ReplyTo = mail.ReplyTo?.ToString(), mail.Subject, TextBody = mail.Text, HtmlBody = mail.Html,
                MessageStream = settings.Stream ?? "outbound",
                Attachments = mail.Attachments.Count == 0 ? null : mail.Attachments.Select(f => new { f.Name, f.Content, f.ContentType }),
            }, options: NoBlanks),
        };
        request.Headers.Add("X-Postmark-Server-Token", settings.Secret);
        request.Headers.Accept.ParseAdd("application/json");
        var (status, body, headers) = await Exchange("Postmark", request, ct);
        var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ErrorCode", out var number) && number.TryGetInt32(out var n) ? n : -1;
        if (status == HttpStatusCode.OK && code == 0) return Text(body, "MessageID");
        var said = Said(Text(body, "Message"), settings);
        throw new IntegrationException(((int)status, code) switch
        {
            (401, _) or (_, 10) => $"Postmark refused the token. Use a server API token, not an account one.{said}",
            (_, 1235 or 1236) => $"Postmark has no usable stream called {settings.Stream ?? "outbound"} on this server.{said}",
            (_, 400 or 401) => $"Postmark does not accept the sender address. Verify it, or its domain, in Postmark.{said}",
            (_, 412 or 413) => $"Postmark has not approved this account for general sending yet.{said}",
            (_, 406) => $"Postmark has blocked a recipient after an earlier bounce or complaint.{said}",
            (429, _) => "Postmark is limiting how much you send. Try again later.",
            ( >= 500, _) => Trouble("Postmark", (int)status),
            _ => $"Postmark refused the message ({(int)status}).{said}",
        }, null, Delivery.Of((int)status), Delivery.Wait(headers));
    }

    private async Task<string?> ResendAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        static IEnumerable<string>? List(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : list.Select(m => m.ToString());
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/emails")
        {
            Content = JsonContent.Create(new
            {
                from = mail.From.ToString(), to = List(mail.To), cc = List(mail.Cc), bcc = List(mail.Bcc), reply_to = mail.ReplyTo?.ToString(), subject = mail.Subject, text = mail.Text, html = mail.Html,
                attachments = mail.Attachments.Count == 0 ? null : mail.Attachments.Select(f => new { filename = f.Name, content = f.Content, content_type = f.ContentType }),
            }, options: NoBlanks),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Secret);
        request.Headers.UserAgent.ParseAdd("Custodia"); // refused without one
        var (status, body, headers) = await Exchange("Resend", request, ct);
        if (status == HttpStatusCode.OK && Text(body, "id") is { } id) return id;
        var (name, words) = (Text(body, "name"), Text(body, "message"));
        var said = Said(words, settings);
        throw new IntegrationException(((int)status, name) switch
        {
            // A bad key has been documented as 400, 401 and 403, so its words decide.
            (401, _) or (_, "missing_api_key" or "restricted_api_key" or "suspended_api_key" or "invalid_permission") => $"Resend refused the API key. Use an active key with sending access.{said}",
            _ when words?.Contains("API key is invalid", StringComparison.OrdinalIgnoreCase) == true => $"Resend refused the API key. Use an active key with sending access.{said}",
            (403, _) => $"Resend did not allow this. Check that the sender's domain is verified in Resend, and that the key may send from it.{said}",
            (_, "daily_quota_exceeded" or "monthly_quota_exceeded") => $"Your Resend plan's sending limit is used up.{said}",
            (429, _) => "Resend is limiting how much you send. Try again later.",
            ( >= 500, _) => Trouble("Resend", (int)status),
            _ => $"Resend refused the message ({(int)status}).{said}",
        }, null, Delivery.Of((int)status), Delivery.Wait(headers));
    }

    private async Task<string?> BrevoAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        // It refuses names longer than 70 characters, and an empty one.
        static object Person(MailboxAddress m) => new { email = m.Address, name = string.IsNullOrWhiteSpace(m.Name) ? null : m.Name.Length <= 70 ? m.Name : m.Name[..(char.IsHighSurrogate(m.Name[69]) ? 69 : 70)] };
        static IEnumerable<object>? List(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : list.Select(Person);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3/smtp/email")
        {
            Content = JsonContent.Create(new
            {
                sender = Person(mail.From), to = List(mail.To), cc = List(mail.Cc), bcc = List(mail.Bcc), replyTo = mail.ReplyTo is null ? null : Person(mail.ReplyTo),
                subject = mail.Subject, textContent = mail.Text, htmlContent = mail.Html,
                attachment = mail.Attachments.Count == 0 ? null : mail.Attachments.Select(f => new { name = f.Name, content = f.Content }),
            }, options: NoBlanks),
        };
        request.Headers.Add("api-key", settings.Secret);
        var (status, body, headers) = await Exchange("Brevo", request, ct);
        if ((int)status is >= 200 and < 300 && Text(body, "messageId") is { } id) return id;
        var said = Said(Text(body, "message"), settings);
        throw new IntegrationException(((int)status, Text(body, "code")) switch
        {
            (402, _) or (_, "not_enough_credits") => $"Your Brevo plan's sending limit is used up.{said}",
            (401, _) => $"Brevo refused the API key. Use an API key, not an SMTP key. If the key is right, allow this server's address under Authorized IPs in Brevo.{said}",
            (403, _) => $"Brevo did not allow this. Check that your Brevo account may send transactional email.{said}",
            (429, _) => "Brevo is limiting how much you send. Try again later.",
            ( >= 500, _) => Trouble("Brevo", (int)status),
            _ => $"Brevo refused the message ({(int)status}). Check that the sender's domain or address is verified there.{said}",
        }, null, Delivery.Of((int)status), Delivery.Wait(headers));
    }

    private async Task<string?> MailjetAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        static object Person(MailboxAddress m) => new { Email = m.Address, Name = string.IsNullOrWhiteSpace(m.Name) ? null : m.Name };
        static IEnumerable<object>? List(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : list.Select(Person);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3.1/send")
        {
            // Template code such as {{ }} is left alone unless TemplateLanguage is set.
            Content = JsonContent.Create(new
            {
                Messages = new[]
                {
                    new
                    {
                        From = Person(mail.From), To = List(mail.To), Cc = List(mail.Cc), Bcc = List(mail.Bcc), ReplyTo = mail.ReplyTo is null ? null : Person(mail.ReplyTo),
                        mail.Subject, TextPart = mail.Text, HTMLPart = mail.Html,
                        Attachments = mail.Attachments.Count == 0 ? null : mail.Attachments.Select(f => new { Filename = f.Name, f.ContentType, Base64Content = f.Content }),
                    },
                },
            }, options: NoBlanks),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.UserName}:{settings.Secret}")));
        var (status, body, headers) = await Exchange("Mailjet", request, ct);
        static JsonElement First(JsonElement from, string name) =>
            from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 ? list[0] : default;
        var message = First(body, "Messages");
        if (status == HttpStatusCode.OK && Text(message, "Status") == "success")
            return First(message, "To") is { ValueKind: JsonValueKind.Object } to && to.TryGetProperty("MessageID", out var id) ? id.ToString() : null;
        // A problem with the message is inside it. A problem with the request is at the top.
        var error = First(message, "Errors") is { ValueKind: JsonValueKind.Object } inner ? inner : body;
        var said = Said(Text(error, "ErrorMessage"), settings);
        throw new IntegrationException(((int)status, Text(error, "ErrorCode")) switch
        {
            (401, _) => $"Mailjet refused the API key and secret key. Check both, and that the key is active.{said}",
            (_, "send-0008") => $"Mailjet did not accept the sender. Add and verify its domain or address there.{said}",
            (403, _) => $"Mailjet did not allow this. Check the key's permissions and the sender's address.{said}",
            (429, _) => "Mailjet is limiting how much you send. Try again later.",
            ( >= 500, _) => Trouble("Mailjet", (int)status),
            _ => $"Mailjet refused the message ({(int)status}). Check that the sender's domain or address is verified there.{said}",
        }, null, Delivery.Of((int)status), Delivery.Wait(headers));
    }

    private async Task<string?> Smtp2GoAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        static IEnumerable<string>? List(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : list.Select(m => m.ToString());
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3/email/send")
        {
            Content = JsonContent.Create(new
            {
                sender = mail.From.ToString(), to = List(mail.To), cc = List(mail.Cc), bcc = List(mail.Bcc), subject = mail.Subject, text_body = mail.Text, html_body = mail.Html,
                custom_headers = mail.ReplyTo is null ? null : new[] { new { header = "Reply-To", value = mail.ReplyTo.ToString() } },
                attachments = mail.Attachments.Count == 0 ? null : mail.Attachments.Select(f => new { filename = f.Name, fileblob = f.Content, mimetype = f.ContentType }),
                fastaccept = false, // otherwise it does not say which recipients failed
            }, options: NoBlanks),
        };
        request.Headers.Add("X-Smtp2go-Api-Key", settings.Secret);
        var (status, body, headers) = await Exchange("SMTP2GO", request, ct);
        var data = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var inner) ? inner : default;
        int Count(string name) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.TryGetInt32(out var n) ? n : 0;
        // It answers 200 even when recipients failed.
        if (status == HttpStatusCode.OK && Count("failed") == 0 && Text(data, "email_id") is { } id) return id;
        var failures = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("failures", out var list) && list.ValueKind == JsonValueKind.Array
            ? string.Join(" ", list.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString())) : null;
        // Its documentation shows errors both at the top and inside data.
        var said = Said(string.IsNullOrEmpty(failures) ? Text(data, "error") ?? Text(body, "error") : failures, settings);
        var partly = status == HttpStatusCode.OK && Count("failed") > 0 && Count("succeeded") > 0;
        var code = Text(data, "error_code") ?? Text(body, "error_code");
        throw new IntegrationException(((int)status, code) switch
        {
            _ when partly => $"SMTP2GO sent the message to some people, but refused {Count("failed")} of them.{said}",
            (_, "E_ApiResponseCodes.ENDPOINT_PERMISSION_DENIED") or (403, _) => $"SMTP2GO did not allow this. The API key needs the /email/send permission.{said}",
            (401, _) => $"SMTP2GO refused the API key. Check that it is right and turned on.{said}",
            (429, _) => "SMTP2GO is limiting how much you send. Try again later.",
            ( >= 500, _) => Trouble("SMTP2GO", (int)status),
            _ => $"SMTP2GO refused the message ({(int)status}). Check that the sender's domain or address is verified there.{said}",
            // Some people have it, so it must not be sent again.
        }, null, partly ? Failure.Unknown : Delivery.Of((int)status), Delivery.Wait(headers));
    }

    /// <summary>Amazon's library signs the request. It never tries again: an email that seemed to fail may have been sent.</summary>
    private async Task<string?> AmazonAsync(EmailSettings settings, Outgoing mail, CancellationToken ct)
    {
        var config = new AmazonSimpleEmailServiceV2Config
        {
            // Servers often have AWS_ENDPOINT_URL set for S3-compatible storage. Email must not follow it there.
            RegionEndpoint = RegionEndpoint.GetBySystemName(settings.Region), IgnoreConfiguredEndpointUrls = true, MaxErrorRetry = 0, HttpClientFactory = new Shared(http), Timeout = TimeSpan.FromSeconds(30),
        };
        static Content Utf8(string data) => new() { Charset = "UTF-8", Data = data };
        // Names must be plain ASCII here, so others are encoded. That can add line breaks, which do not belong in an address.
        static string Plain(MailboxAddress m) => m.ToString(true).ReplaceLineEndings("");
        static List<string>? List(IReadOnlyList<MailboxAddress> list) => list.Count == 0 ? null : [.. list.Select(Plain)];
        try
        {
            using var client = settings.UsesServerIdentity ? new AmazonSimpleEmailServiceV2Client(config) : new AmazonSimpleEmailServiceV2Client(
                settings.Secrets is [var key, var session] ? new SessionAWSCredentials(settings.UserName, key, session) : new BasicAWSCredentials(settings.UserName, settings.Secret), config);
            var sent = await client.SendEmailAsync(new SendEmailRequest
            {
                FromEmailAddress = Plain(mail.From), ReplyToAddresses = mail.ReplyTo is null ? null : [Plain(mail.ReplyTo)], Destination = new() { ToAddresses = List(mail.To), CcAddresses = List(mail.Cc), BccAddresses = List(mail.Bcc) }, ConfigurationSetName = settings.ConfigurationSet,
                Content = new()
                {
                    Simple = new()
                    {
                        Subject = Utf8(mail.Subject), Body = new() { Text = Utf8(mail.Text), Html = mail.Html is null ? null : Utf8(mail.Html) },
                        Attachments = mail.Attachments.Count == 0 ? null : [.. mail.Attachments.Select(f => new Attachment { FileName = f.Name, ContentType = f.ContentType, RawContent = new MemoryStream(f.Content) })],
                    },
                },
            }, ct);
            return sent.MessageId;
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new IntegrationException("Amazon SES did not answer in time. The email may still have been sent.", e, Failure.Unknown); }
        catch (AmazonServiceException e) when (e.StatusCode != 0)
        {
            var said = Said(e.Message, settings);
            throw new IntegrationException((e, e.ErrorCode, (int)e.StatusCode) switch
            {
                (MessageRejectedException, _, _) => $"Amazon SES refused the message in {settings.Region}. Verify the sender in that region. While the account is in the sandbox, every recipient must be verified too.{said}",
                (MailFromDomainNotVerifiedException, _, _) => $"The sender's custom MAIL FROM domain is not verified in Amazon SES.{said}",
                (NotFoundException, _, _) => $"Amazon SES has no configuration set called {settings.ConfigurationSet} in {settings.Region}.{said}",
                (AccountSuspendedException or SendingPausedException, _, _) => $"Amazon SES has stopped this account or configuration set from sending.{said}",
                (LimitExceededException or TooManyRequestsException, _, _) or (_, "Throttling" or "ThrottlingException", _) or (_, _, 429) => "Amazon SES is limiting how much you send. Try again later.",
                (_, "ExpiredTokenException" or "ExpiredToken" or "RequestExpired", _) => "The temporary AWS keys have expired. Enter new ones, or use a role.",
                (_, "UnrecognizedClientException" or "InvalidClientTokenId" or "InvalidSignatureException" or "SignatureDoesNotMatch" or "IncompleteSignature", _) =>
                    $"AWS refused the access key. Check the key, its secret and the server's clock.{said}",
                (_, _, 401 or 403) => $"AWS did not allow this. The key or role needs the ses:SendEmail permission for this sender.{said}",
                (_, _, >= 500) => Trouble("Amazon SES", (int)e.StatusCode),
                _ => $"Amazon SES refused the message ({(int)e.StatusCode}).{said}",
            }, e, e is LimitExceededException or TooManyRequestsException || e.ErrorCode is "Throttling" or "ThrottlingException" ? Failure.Temporary : Delivery.Of((int)e.StatusCode));
        }
        catch (Exception e) when (settings.UsesServerIdentity && e is AmazonClientException && e.InnerException is not HttpRequestException)
        { throw new IntegrationException("This server has no AWS identity to send with. Give it a role, or enter an access key.", e); }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException)
        { throw Unreachable("Amazon SES", e); }
    }

    /// <summary>Lets Amazon's library use the same connections as the other providers.</summary>
    private sealed class Shared(HttpClient http) : Amazon.Runtime.HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig config) => http;
        public override bool UseSDKHttpClientCaching(IClientConfig config) => false;
        public override bool DisposeHttpClientsAfterUse(IClientConfig config) => false;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseHeaders Headers)> Exchange(string provider, HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonElement body = default;
            try { using var json = JsonDocument.Parse(text); body = json.RootElement.Clone(); }
            catch (JsonException) { /* some errors are plain text or empty */ }
            return (response.StatusCode, body, response.Headers);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new IntegrationException($"{provider} did not answer in time. The email may still have been sent.", e, Failure.Unknown);
        }
        catch (HttpRequestException e) { throw Unreachable(provider, e); }
    }

    private static string Trouble(string provider, int status) =>
        $"{provider} has a problem ({status}). {(Delivery.Of(status) == Failure.Unknown ? "The email may still have been sent." : "Try again later.")}";

    private static IntegrationException Unreachable(string provider, Exception e) => Delivery.Of(e) is Failure.Temporary
        ? new($"{provider} could not be reached. Check that the server may connect to the internet.", e, Failure.Temporary)
        : new($"The connection to {provider} was lost. The email may still have been sent.", e, Failure.Unknown);

    private static readonly JsonSerializerOptions NoBlanks = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static string? Text(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The provider's own words, kept short and never with the secret in them.</summary>
    private static string Said(string? message, EmailSettings settings)
    {
        if (string.IsNullOrWhiteSpace(message)) return "";
        var safe = settings.Secrets.Where(s => s.Length > 0).Aggregate(message, (all, secret) => all.Replace(secret, "(hidden)", StringComparison.Ordinal)).ReplaceLineEndings(" ").Trim();
        return $" It said: {(safe.Length > 200 ? safe[..200] : safe)}";
    }
}
