using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Custodia.Domain.Common;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Custodia.Infrastructure.Access;

/// <param name="Group">Exactly what the provider sends: an object ID from Entra ID, usually a name from Okta.</param>
/// <param name="Name">A reminder for administrators.</param>
public sealed record SsoGroup(string Group, string? Name, Guid RoleId, Guid? DepartmentId);

public sealed record SsoSettings
{
    public bool Enabled { get; init; }
    /// <summary>Shown on the button: "Sign in with Microsoft".</summary>
    public string Name { get; init; } = "";
    /// <summary>The provider's issuer address.</summary>
    public string Authority { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string? Secret { get; init; }
    public string Scopes { get; init; } = "openid profile email";
    public string GroupsClaim { get; init; } = "groups";
    /// <summary>The address people use for this server. The provider sends them back to it.</summary>
    public string PublicUrl { get; init; } = "";
    public int SessionHours { get; init; } = 12;
    /// <summary>In order: the first one that someone belongs to decides their role.</summary>
    public IReadOnlyList<SsoGroup> Groups { get; init; } = [];

    public string RedirectUrl => $"{PublicUrl}/sign-in/callback";

    /// <summary>Returns this when usable, otherwise throws with the field to fix.</summary>
    public SsoSettings Checked()
    {
        if (Name.Length is 0 or > 60) throw new DomainException("Enter a name for the button, up to 60 characters.", "Name");
        if (!IsSafe(Authority)) throw new DomainException("Enter the provider's address, starting with https://.", "Authority");
        if (ClientId.Length is 0 or > 200) throw new DomainException("Enter the client ID.", "ClientId");
        if (string.IsNullOrEmpty(Secret)) throw new DomainException("Enter the client secret.", "Secret");
        if (!Scopes.Split(' ').Contains("openid")) throw new DomainException("The scopes must include openid.", "Scopes");
        if (GroupsClaim.Length is 0 or > 200) throw new DomainException("Enter the name of the claim that lists groups.", "GroupsClaim");
        if (!IsSafe(PublicUrl) || new Uri(PublicUrl).AbsolutePath != "/") throw new DomainException("Enter this server's address, starting with https:// and without a path.", "PublicUrl");
        if (SessionHours is < 1 or > 720) throw new DomainException("Hours must be from 1 to 720.", "SessionHours");
        if (Groups.Any(g => g.Group.Length is 0 or > 200 || g.Name?.Length > 200)) throw new DomainException("Enter each group's ID or name, up to 200 characters.", "Groups");
        if (Groups.Count > 200 || Groups.DistinctBy(g => g.Group).Count() != Groups.Count) throw new DomainException("Each group can be listed once, and up to 200 in total.", "Groups");
        return this;
    }

    /// <summary>Plain HTTP is only for a provider or server on this same computer, which is how it is tested.</summary>
    internal static bool IsSafe(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

    public override string ToString() => $"{Name} {Authority}"; // never the secret
}

/// <param name="Id">The provider's permanent ID. Names and email addresses can be reused for someone else.</param>
public sealed record SsoIdentity(string Issuer, string Id, string UserName, string DisplayName, IReadOnlyList<string> Groups);

/// <summary>OpenID Connect authorisation code flow with PKCE. Every answer from the provider is checked before it is believed.</summary>
public sealed class OpenIdProvider(TimeProvider clock) : IDisposable
{
    private static readonly string[] Algorithms = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];
    // No redirects: the client secret must only ever go to the address the provider published.
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly ConcurrentDictionary<string, (OpenIdConnectConfiguration Found, DateTimeOffset At)> _known = new();

    public async Task<string> StartUrlAsync(SsoSettings settings, string state, string nonce, string codeVerifier, CancellationToken ct)
    {
        var provider = await DiscoverAsync(settings, ct);
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = settings.ClientId, ["redirect_uri"] = settings.RedirectUrl, ["scope"] = settings.Scopes,
            ["state"] = state, ["nonce"] = nonce, ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier))),
        };
        return provider.AuthorizationEndpoint + (provider.AuthorizationEndpoint.Contains('?') ? "&" : "?")
            + string.Join("&", query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
    }

    /// <summary>What the provider publishes about itself, kept for an hour.</summary>
    public async Task<OpenIdConnectConfiguration> DiscoverAsync(SsoSettings settings, CancellationToken ct, bool again = false)
    {
        var authority = settings.Authority.TrimEnd('/');
        if (!again && _known.TryGetValue(authority, out var known) && known.At > clock.GetUtcNow().AddHours(-1)) return known.Found;
        OpenIdConnectConfiguration found;
        try
        {
            found = await OpenIdConnectConfigurationRetriever.GetAsync($"{authority}/.well-known/openid-configuration",
                new HttpDocumentRetriever(_http) { RequireHttps = !new Uri(authority).IsLoopback }, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { throw new IntegrationException("The sign-in provider could not be reached. Check its address.", e); }
        if (found.Issuer?.TrimEnd('/') != authority)
            throw new IntegrationException($"The sign-in provider calls itself {found.Issuer}. Its address must be entered exactly like that. For Entra ID, use your own directory (tenant) ID.");
        if (!SsoSettings.IsSafe(found.TokenEndpoint) || !SsoSettings.IsSafe(found.AuthorizationEndpoint?.Split('?')[0]))
            throw new IntegrationException("The sign-in provider does not use HTTPS.");
        _known[authority] = (found, clock.GetUtcNow());
        return found;
    }

    public async Task<SsoIdentity> FinishAsync(SsoSettings settings, string code, string nonce, string codeVerifier, CancellationToken ct)
    {
        var provider = await DiscoverAsync(settings, ct);
        var (idToken, accessToken) = await ExchangeAsync(settings, provider, code, codeVerifier, ct);
        var result = await ValidateAsync(settings, provider, idToken);
        if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // The provider may have changed its keys since they were last read. IdentityModel's own ConfigurationManager only
            // refreshes in the background and every few minutes, which would refuse everyone until then.
            result = await ValidateAsync(settings, await DiscoverAsync(settings, ct, again: true), idToken);
        }
        if (!result.IsValid) throw new IntegrationException("The sign-in provider's answer could not be verified.", result.Exception);

        using var token = JsonDocument.Parse(Base64UrlEncoder.Decode(((JsonWebToken)result.SecurityToken).EncodedPayload));
        var claims = token.RootElement;
        if (Text(claims, "nonce") != nonce || Text(claims, "azp") is { } party && party != settings.ClientId)
            throw new IntegrationException("The sign-in provider's answer was for a different sign-in.");
        var subject = Text(claims, "sub") ?? throw new IntegrationException("The sign-in provider did not say who signed in.");

        // Okta and others keep the token short and give the rest here.
        using var more = accessToken is not null && SsoSettings.IsSafe(provider.UserInfoEndpoint)
            && (!claims.TryGetProperty(settings.GroupsClaim, out _) || Text(claims, "name") is null)
            ? await UserInfoAsync(provider.UserInfoEndpoint, accessToken, subject, ct) : null;
        string? Claim(string name) => Text(claims, name) ?? (more is null ? null : Text(more.RootElement, name));
        var groups = claims.TryGetProperty(settings.GroupsClaim, out var own) ? own
            : more is not null && more.RootElement.TryGetProperty(settings.GroupsClaim, out var extra) ? extra : default;
        if (groups.ValueKind == JsonValueKind.Undefined && (claims.TryGetProperty("hasgroups", out _)
            || claims.TryGetProperty("_claim_names", out var elsewhere) && elsewhere.TryGetProperty(settings.GroupsClaim, out _)))
            throw new IntegrationException("You are in too many groups for Microsoft to list. Ask your administrator to send only the groups assigned to the application.");

        // Entra ID's "sub" changes if the app is registered again. Its object ID never does.
        var id = Text(claims, "oid") is { } oid && Text(claims, "tid") is { } tenant && provider.Issuer.Contains(tenant) ? oid : subject;
        var userName = Claim("preferred_username") ?? Claim("email") ?? id;
        return new(provider.Issuer, id, userName, Claim("name") ?? userName, groups.ValueKind switch
        {
            JsonValueKind.Array => [.. groups.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.String).Select(g => g.GetString()!)],
            JsonValueKind.String => [groups.GetString()!],
            _ => [],
        });
    }

    private async Task<(string IdToken, string? AccessToken)> ExchangeAsync(SsoSettings settings, OpenIdConnectConfiguration provider, string code, string codeVerifier, CancellationToken ct)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = settings.RedirectUrl, ["code_verifier"] = codeVerifier };
        using var request = new HttpRequestMessage(HttpMethod.Post, provider.TokenEndpoint);
        // Basic is the standard's default, so it applies when the provider does not say.
        var ways = provider.TokenEndpointAuthMethodsSupported;
        if (ways.Count == 0 || ways.Contains("client_secret_basic"))
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(settings.ClientId)}:{Uri.EscapeDataString(settings.Secret!)}")));
        else (form["client_id"], form["client_secret"]) = (settings.ClientId, settings.Secret!);
        request.Content = new FormUrlEncodedContent(form);
        using var body = await SendAsync(request, ct);
        if (Text(body.RootElement, "id_token") is { } idToken) return (idToken, Text(body.RootElement, "access_token"));
        throw new IntegrationException(Text(body.RootElement, "error") is "invalid_client" or "unauthorized_client"
            ? "The sign-in provider refused Custodia's client secret. Ask your administrator to check that it has not expired."
            : "The sign-in provider did not complete the sign-in. Try again.");
    }

    private async Task<JsonDocument?> UserInfoAsync(string address, string accessToken, string subject, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", accessToken) } };
        var info = await SendAsync(request, ct);
        if (Text(info.RootElement, "sub") == subject) return info; // the standard requires this check
        info.Dispose();
        return null;
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await _http.SendAsync(request, ct);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new IntegrationException("The sign-in provider could not be reached. Try again.", e);
        }
    }

    private Task<TokenValidationResult> ValidateAsync(SsoSettings settings, OpenIdConnectConfiguration provider, string idToken) =>
        new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = provider.Issuer, ValidAudience = settings.ClientId, IssuerSigningKeys = provider.SigningKeys, ValidAlgorithms = Algorithms,
            RequireSignedTokens = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromMinutes(2),
            // The limits are moved, not the token's times, which can be the smallest or largest date there is.
            LifetimeValidator = (from, to, _, p) => clock.GetUtcNow().UtcDateTime is var now && to > now - p.ClockSkew && !(from > now + p.ClockSkew),
        });

    private static string? Text(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    public void Dispose() => _http.Dispose();
}
