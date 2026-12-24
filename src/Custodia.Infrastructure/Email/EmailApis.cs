using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Custodia.Domain.Common;
using MimeKit;

namespace Custodia.Infrastructure.Email;

/// <summary>Sends through a provider's own web API, over HTTPS only. The host always comes from the approved list.</summary>
public sealed class EmailApis(HttpClient http)
{
    /// <returns>The provider's ID for the message, if it gave one.</returns>
    public Task<string?> SendAsync(EmailSettings settings, IReadOnlyList<MailboxAddress> to, string subject, string text, CancellationToken ct) => settings.Provider switch
    {
        EmailProvider.Mailgun => MailgunAsync(settings, to, subject, text, ct),
        EmailProvider.SendGrid => SendGridAsync(settings, to, subject, text, ct),
        EmailProvider.Postmark => PostmarkAsync(settings, to, subject, text, ct),
        _ => throw new IntegrationException("Email is not set up."),
    };

    private async Task<string?> MailgunAsync(EmailSettings settings, IReadOnlyList<MailboxAddress> to, string subject, string text, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        void Add(string name, string value)
        {
            var part = new StringContent(value, Encoding.UTF8);
            part.Headers.ContentType = null; // a plain field, not a file
            form.Add(part, $"\"{name}\"");
        }
        Add("from", settings.From!);
        foreach (var address in to) Add("to", address.ToString());
        Add("subject", subject);
        Add("text", text);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3/{Uri.EscapeDataString(settings.Domain!)}/messages") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"api:{settings.Secret}")));
        var (status, body, _) = await Exchange("Mailgun", request, ct);
        if (status == HttpStatusCode.OK) return Text(body, "id");
        var said = Said(Text(body, "message"), settings);
        throw new IntegrationException((int)status switch
        {
            401 or 403 => $"Mailgun refused the sending key. Check the key, and that the {settings.Region} region is where your domain is.{said}",
            404 => $"Mailgun does not know the domain {settings.Domain} in the {settings.Region} region. Check both.{said}",
            420 or 429 => "Mailgun is limiting how much you send. Try again later.",
            >= 500 => $"Mailgun has a problem ({(int)status}). Try again later.",
            _ => $"Mailgun refused the message ({(int)status}).{said}",
        });
    }

    private async Task<string?> SendGridAsync(EmailSettings settings, IReadOnlyList<MailboxAddress> to, string subject, string text, CancellationToken ct)
    {
        static object Person(MailboxAddress m) => string.IsNullOrEmpty(m.Name) ? new { email = m.Address } : new { email = m.Address, name = m.Name };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/v3/mail/send")
        {
            Content = JsonContent.Create(new
            {
                personalizations = new[] { new { to = to.Select(Person) } },
                from = Person(MailboxAddress.Parse(settings.From!)), subject, content = new[] { new { type = "text/plain", value = text } },
            }),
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
            >= 500 => $"SendGrid has a problem ({(int)status}). Try again later.",
            _ => $"SendGrid refused the message ({(int)status}).{said}",
        });
    }

    private async Task<string?> PostmarkAsync(EmailSettings settings, IReadOnlyList<MailboxAddress> to, string subject, string text, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{settings.Host}/email")
        {
            Content = JsonContent.Create(new { From = settings.From, To = string.Join(", ", to), Subject = subject, TextBody = text, MessageStream = settings.Stream ?? "outbound" },
                options: JsonSerializerOptions.Default), // Postmark's names start with capitals
        };
        request.Headers.Add("X-Postmark-Server-Token", settings.Secret);
        request.Headers.Accept.ParseAdd("application/json");
        var (status, body, _) = await Exchange("Postmark", request, ct);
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
            ( >= 500, _) => $"Postmark has a problem ({(int)status}). Try again later.",
            _ => $"Postmark refused the message ({(int)status}).{said}",
        });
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
            throw new IntegrationException($"{provider} did not answer in time. The email may still have been sent.", e);
        }
        catch (HttpRequestException e) { throw new IntegrationException($"{provider} could not be reached. Check that the server may connect to the internet.", e); }
    }

    private static string? Text(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The provider's own words, kept short and never with the secret in them.</summary>
    private static string Said(string? message, EmailSettings settings)
    {
        if (string.IsNullOrWhiteSpace(message)) return "";
        var safe = message.Replace(settings.Secret!, "(hidden)", StringComparison.Ordinal).ReplaceLineEndings(" ").Trim();
        return $" It said: {(safe.Length > 200 ? safe[..200] : safe)}";
    }
}
