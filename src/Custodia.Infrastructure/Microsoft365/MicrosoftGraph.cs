using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Custodia.Domain.Common;
using Custodia.Infrastructure.Email;
using Microsoft.Extensions.Configuration;

namespace Custodia.Infrastructure.Microsoft365;

/// <summary>The customer's own app registration in Entra ID.</summary>
/// <param name="Secret">Null signs in with the certificate that the server's administrator provides.</param>
public sealed partial record MicrosoftApp(string TenantId, string ClientId, string? Secret)
{
    public static bool IsDirectoryId(string? id) => DirectoryId().IsMatch(id ?? "");
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{3,250}$")] private static partial Regex DirectoryId();
    public override string ToString() => TenantId; // never the secret
}

public sealed record DirectoryUser(string Id, string Name, string? Email, string? EmployeeId, string? Department, bool IsEnabled);

/// <summary>Calls Microsoft Graph as the customer's app, with only the permissions their administrator approved.</summary>
public sealed class MicrosoftGraph(HttpClient http, IConfiguration configuration)
{
    // Changed only for Microsoft's separate national clouds.
    private readonly string _login = (configuration["Microsoft:LoginUrl"] ?? "https://login.microsoftonline.com").TrimEnd('/');
    private readonly string _graph = (configuration["Microsoft:GraphUrl"] ?? "https://graph.microsoft.com").TrimEnd('/');

    private readonly string? _certificate = configuration["Microsoft:CertificatePath"] is { Length: > 0 } path ? path : null;
    /// <summary>The server's administrator has provided a certificate to sign in to Microsoft with.</summary>
    public bool HasCertificate => _certificate is not null;

    /// <summary>For Exchange Online's mail server, which refuses tokens made for Graph. Always a new one, so it cannot have expired.</summary>
    public Task<string> SmtpTokenAsync(MicrosoftApp app, CancellationToken ct) => TokenAsync(app, ct, "https://outlook.office365.com");

    public async Task SendMailAsync(MicrosoftApp app, Outgoing mail, CancellationToken ct)
    {
        // Names are left out, because Microsoft uses the ones it knows.
        static object[] People(params IEnumerable<MimeKit.MailboxAddress> list) => [.. list.Select(m => new { emailAddress = new { address = m.Address } })];
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_graph}/v1.0/users/{Uri.EscapeDataString(mail.From.Address)}/sendMail")
        {
            Content = JsonContent.Create(new
            {
                message = new
                {
                    subject = mail.Subject, body = new { contentType = mail.Html is null ? "Text" : "HTML", content = mail.Html ?? mail.Text },
                    toRecipients = People(mail.To), ccRecipients = People(mail.Cc), bccRecipients = People(mail.Bcc), replyTo = mail.ReplyTo is null ? [] : People(mail.ReplyTo),
                    attachments = mail.Attachments.Select(f => new Dictionary<string, object>
                    { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = f.Name, ["contentType"] = f.ContentType, ["contentBytes"] = f.Content }),
                },
                saveToSentItems = false,
            }),
        };
        using var _ = await SendAsync(await TokenAsync(app, ct), request, ct, sends: true);
    }

    public async Task<List<(string Id, string Name)>> GroupsAsync(MicrosoftApp app, string? search, CancellationToken ct)
    {
        // Quotes and backslashes would end the search text early.
        var text = new string([.. (search ?? "").Where(c => c is not ('"' or '\\'))]).Trim();
        var query = text.Length == 0 ? "$orderby=displayName" : $"$search={Uri.EscapeDataString($"\"displayName:{text}\"")}";
        using var body = await GetAsync(await TokenAsync(app, ct), $"{_graph}/v1.0/groups?{query}&$select=id,displayName&$count=true&$top=50", ct);
        return [.. body.RootElement.GetProperty("value").EnumerateArray().Select(g => (g.GetProperty("id").GetString()!, Text(g, "displayName") ?? "Unnamed group"))];
    }

    /// <summary>Everyone in the groups and the groups inside them. Throws rather than return part of the answer.</summary>
    public async Task<List<DirectoryUser>> MembersAsync(MicrosoftApp app, IEnumerable<string> groups, CancellationToken ct)
    {
        var (found, token) = (new List<DirectoryUser>(), await TokenAsync(app, ct));
        foreach (var group in groups)
        {
            var next = $"{_graph}/v1.0/groups/{Uri.EscapeDataString(group)}/transitiveMembers/microsoft.graph.user"
                + "?$select=id,displayName,mail,userPrincipalName,employeeId,department,accountEnabled&$count=true&$top=999";
            while (next is not null)
            {
                using var body = await GetAsync(token, next, ct);
                foreach (var user in body.RootElement.GetProperty("value").EnumerateArray())
                {
                    // Microsoft answers with blanks, not an error, when the app may see a group but not the people in it.
                    if (Trimmed(user, "displayName") is not { } name || !user.TryGetProperty("accountEnabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new IntegrationException("Microsoft hid people's details. Ask an administrator to approve the User.Read.All permission for the app.");
                    found.Add(new(user.GetProperty("id").GetString()!, Short(name, 200), Trimmed(user, "mail") ?? Trimmed(user, "userPrincipalName"),
                        Trimmed(user, "employeeId") is { } number ? Short(number, 100) : null, Trimmed(user, "department"), enabled.GetBoolean()));
                }
                if (found.Count > MostPeople) throw new IntegrationException($"The chosen groups hold more than {MostPeople:N0} people. Choose smaller groups.");
                next = Text(body.RootElement, "@odata.nextLink");
                // The token goes with every request, so it must stay with Microsoft.
                if (next is not null && !next.StartsWith(_graph + "/", StringComparison.OrdinalIgnoreCase)) throw new IntegrationException("Microsoft's answer pointed somewhere unexpected.");
            }
        }
        return found;
    }

    private const int MostPeople = 100_000;
    private static string? Trimmed(JsonElement user, string name) => Text(user, name)?.Trim() is { Length: > 0 } text ? text : null;
    private static string Short(string text, int most) => text.Length <= most ? text : text[..most];

    private async Task<JsonDocument> GetAsync(string token, string address, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("ConsistencyLevel", "eventual"); // needed for searching and for asking only for users
        return await SendAsync(token, request, ct) ?? throw new IntegrationException("Microsoft's answer was empty. Try again.");
    }

    private async Task<JsonDocument?> SendAsync(string token, HttpRequestMessage request, CancellationToken ct, bool sends = false)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var (status, body, wait) = await Exchange(request, ct, sends);
        if ((int)status < 300) return body;
        using (body)
        {
            var code = Text(body, "error", "code") ?? status.ToString();
            throw new IntegrationException(status switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => $"Microsoft refused access ({code}). Check that an administrator approved the app's permissions for this mailbox or directory.",
                HttpStatusCode.NotFound => $"Microsoft could not find that mailbox or group ({code}).",
                HttpStatusCode.TooManyRequests => "Microsoft is limiting requests. Try again in a few minutes.",
                _ => $"Microsoft could not complete the request ({code}).{(sends && Delivery.Of((int)status) == Failure.Unknown ? " The email may still have been sent." : "")}",
            }, null, Delivery.Of((int)status), wait);
        }
    }

    private async Task<string> TokenAsync(MicrosoftApp app, CancellationToken ct, string? audience = null)
    {
        var address = $"{_login}/{Uri.EscapeDataString(app.TenantId)}/oauth2/v2.0/token";
        var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = app.ClientId, ["scope"] = $"{audience ?? _graph}/.default" };
        if (app.Secret is not null) form["client_secret"] = app.Secret;
        else
        {
            form["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
            form["client_assertion"] = Assertion(app.ClientId, address);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(form) };
        var (status, body, wait) = await Exchange(request, ct);
        using (body)
        {
            if (Text(body, "access_token") is { } token) return token;
            var detail = Text(body, "error_description") ?? "";
            throw new IntegrationException(true switch
            {
                _ when detail.Contains("AADSTS7000222") => "The Microsoft client secret has expired. Create a new one in Entra ID and enter it here.",
                _ when detail.Contains("AADSTS7000215") => "Microsoft refused the client secret. Enter the secret's value, not its ID.",
                _ when detail.Contains("AADSTS700027") => "Microsoft refused the server's certificate. Upload its public part to the app in Entra ID, and check that it has not expired.",
                _ when detail.Contains("AADSTS700016") => "Microsoft does not know this application (client) ID in that directory.",
                _ when detail.Contains("AADSTS90002") => "Microsoft does not know this directory (tenant) ID.",
                _ => $"Microsoft refused to sign the app in ({Text(body, "error") ?? "no details"}).",
            }, null, status == HttpStatusCode.TooManyRequests || (int)status >= 500 ? Failure.Temporary : Failure.Refused, wait); // nothing is sent before signing in
        }
    }

    /// <summary>Proves that the server holds the certificate's key, without sending it. See learn.microsoft.com/entra/identity-platform/certificate-credentials.</summary>
    private string Assertion(string clientId, string audience)
    {
        // Read each time, so a renewed certificate is used without a restart.
        using var certificate = Certificate();
        using var key = certificate.GetRSAPrivateKey() ?? throw new IntegrationException("The server's Microsoft certificate needs an RSA private key.");
        static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = DateTimeOffset.UtcNow;
        var header = new Dictionary<string, object> { ["alg"] = "PS256", ["typ"] = "JWT", ["x5t#S256"] = Encode(certificate.GetCertHash(HashAlgorithmName.SHA256)) };
        var claims = new Dictionary<string, object>
        {
            ["aud"] = audience, ["iss"] = clientId, ["sub"] = clientId, ["jti"] = Guid.NewGuid().ToString(),
            ["nbf"] = now.AddMinutes(-1).ToUnixTimeSeconds(), ["exp"] = now.AddMinutes(5).ToUnixTimeSeconds(),
        };
        var text = $"{Encode(JsonSerializer.SerializeToUtf8Bytes(header))}.{Encode(JsonSerializer.SerializeToUtf8Bytes(claims))}";
        return $"{text}.{Encode(key.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))}";
    }

    private X509Certificate2 Certificate()
    {
        if (_certificate is null) throw new IntegrationException("This server has no Microsoft certificate. Its administrator sets Microsoft__CertificatePath, or you can use a client secret.");
        X509Certificate2 certificate;
        try
        {
            certificate = Path.GetExtension(_certificate).ToLowerInvariant() is ".pfx" or ".p12"
                ? X509CertificateLoader.LoadPkcs12FromFile(_certificate, configuration["Microsoft:CertificatePassword"]) : X509Certificate2.CreateFromPemFile(_certificate);
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        { throw new IntegrationException("The server's Microsoft certificate could not be read. Its administrator should check the file, its password and its private key.", e); }
        if (certificate.NotAfter > DateTime.Now) return certificate;
        using (certificate) throw new IntegrationException($"The server's Microsoft certificate expired on {certificate.NotAfter:d MMMM yyyy}. Its administrator must replace it.");
    }

    private async Task<(HttpStatusCode, JsonDocument?, TimeSpan? Wait)> Exchange(HttpRequestMessage request, CancellationToken ct, bool sends = false)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var wait = Delivery.Wait(response.Headers);
            try { return (response.StatusCode, text.Length == 0 ? null : JsonDocument.Parse(text), wait); }
            catch (JsonException) { return (response.StatusCode, null, wait); }
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw sends && Delivery.Of(e) == Failure.Unknown ? new IntegrationException("Microsoft did not answer. The email may still have been sent.", e, Failure.Unknown)
                : new IntegrationException("Microsoft could not be reached. Check that the server may connect to the internet.", e, Failure.Temporary);
        }
    }

    private static string? Text(JsonDocument? body, params string[] path) => body is null ? null : Text(body.RootElement, path);

    private static string? Text(JsonElement at, params string[] path)
    {
        foreach (var name in path) if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(name, out at)) return null;
        return at.ValueKind == JsonValueKind.String && at.GetString() is { Length: > 0 } text ? text : null;
    }
}
