using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Custodia.Domain.Common;
using Microsoft.Extensions.Configuration;

namespace Custodia.Infrastructure.Microsoft365;

/// <summary>The customer's own app registration in Entra ID.</summary>
public sealed partial record MicrosoftApp(string TenantId, string ClientId, string Secret)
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

    public async Task SendMailAsync(MicrosoftApp app, string from, IEnumerable<string> to, string subject, string text, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_graph}/v1.0/users/{Uri.EscapeDataString(from)}/sendMail")
        {
            Content = JsonContent.Create(new
            {
                message = new
                {
                    subject, body = new { contentType = "Text", content = text },
                    toRecipients = to.Select(address => new { emailAddress = new { address } }),
                },
                saveToSentItems = false,
            }),
        };
        using var _ = await SendAsync(await TokenAsync(app, ct), request, ct);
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

    private async Task<JsonDocument?> SendAsync(string token, HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var (status, body) = await Exchange(request, ct);
        if ((int)status < 300) return body;
        using (body)
        {
            var code = Text(body, "error", "code") ?? status.ToString();
            throw new IntegrationException(status switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => $"Microsoft refused access ({code}). Check that an administrator approved the app's permissions for this mailbox or directory.",
                HttpStatusCode.NotFound => $"Microsoft could not find that mailbox or group ({code}).",
                HttpStatusCode.TooManyRequests => "Microsoft is limiting requests. Try again in a few minutes.",
                _ => $"Microsoft could not complete the request ({code}).",
            });
        }
    }

    private async Task<string> TokenAsync(MicrosoftApp app, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_login}/{Uri.EscapeDataString(app.TenantId)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = app.ClientId, ["client_secret"] = app.Secret, ["scope"] = $"{_graph}/.default",
            }),
        };
        var (_, body) = await Exchange(request, ct);
        using (body)
        {
            if (Text(body, "access_token") is { } token) return token;
            var detail = Text(body, "error_description") ?? "";
            throw new IntegrationException(true switch
            {
                _ when detail.Contains("AADSTS7000222") => "The Microsoft client secret has expired. Create a new one in Entra ID and enter it here.",
                _ when detail.Contains("AADSTS7000215") => "Microsoft refused the client secret. Enter the secret's value, not its ID.",
                _ when detail.Contains("AADSTS700016") => "Microsoft does not know this application (client) ID in that directory.",
                _ when detail.Contains("AADSTS90002") => "Microsoft does not know this directory (tenant) ID.",
                _ => $"Microsoft refused to sign the app in ({Text(body, "error") ?? "no details"}).",
            });
        }
    }

    private async Task<(HttpStatusCode, JsonDocument?)> Exchange(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            try { return (response.StatusCode, text.Length == 0 ? null : JsonDocument.Parse(text)); }
            catch (JsonException) { return (response.StatusCode, null); }
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new IntegrationException("Microsoft could not be reached. Check that the server may connect to the internet.", e);
        }
    }

    private static string? Text(JsonDocument? body, params string[] path) => body is null ? null : Text(body.RootElement, path);

    private static string? Text(JsonElement at, params string[] path)
    {
        foreach (var name in path) if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(name, out at)) return null;
        return at.ValueKind == JsonValueKind.String && at.GetString() is { Length: > 0 } text ? text : null;
    }
}
