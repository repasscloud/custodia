using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Custodia.ApiTests;

/// <summary>An OpenID Connect provider that a test can make lie. The honest path is also tested against a real one, Dex.</summary>
public sealed class SignInProvider : IAsyncLifetime
{
    public const string ClientId = "custodia", Secret = "provider-secret";
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, (string Challenge, string Token)> _codes = new();
    public string Address { get; private set; } = "";
    public RsaSecurityKey Key { get; private set; } = NewKey();
    public Dictionary<string, object>? UserInfo { get; set; }

    public static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };
    public void RotateKey() => Key = NewKey();

    public SignInProvider()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapGet("/.well-known/openid-configuration", () => new Dictionary<string, object>
        {
            ["issuer"] = Address, ["authorization_endpoint"] = Address + "/authorize", ["token_endpoint"] = Address + "/token",
            ["jwks_uri"] = Address + "/keys", ["userinfo_endpoint"] = Address + "/userinfo",
        });
        _app.MapGet("/keys", () =>
        {
            var key = Key.Rsa.ExportParameters(false);
            return new { keys = new[] { new { kty = "RSA", use = "sig", kid = Key.KeyId, n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) } } };
        });
        _app.MapGet("/userinfo", () => UserInfo is null ? Results.NotFound() : Results.Json(UserInfo));
        _app.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            if (request.Headers.Authorization != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ClientId}:{Secret}")))
                return Results.Json(new { error = "invalid_client" }, statusCode: 401);
            if (!_codes.TryRemove(form["code"].ToString(), out var issued) || issued.Challenge != Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))))
                return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            return Results.Json(new { id_token = issued.Token, access_token = "access", token_type = "Bearer" });
        });
    }

    /// <summary>Signs someone in at the address the server sent the browser to, and returns the code for the callback.</summary>
    public (string Code, string State) SignIn(Uri authorise, Dictionary<string, object> claims, SecurityKey? key = null, bool unsigned = false)
    {
        var query = QueryHelpers.ParseQuery(authorise.Query);
        Assert.Equal("S256", query["code_challenge_method"]);
        var all = new Dictionary<string, object>
        {
            ["iss"] = Address, ["aud"] = ClientId, ["nonce"] = query["nonce"].ToString(), ["exp"] = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
        foreach (var (name, value) in claims) all[name] = value;
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Claims = all, SigningCredentials = unsigned ? null : new SigningCredentials(key ?? Key, SecurityAlgorithms.RsaSha256),
        });
        var code = Guid.NewGuid().ToString("N");
        _codes[code] = (query["code_challenge"].ToString(), token);
        return (code, query["state"].ToString());
    }

    public async ValueTask InitializeAsync()
    {
        await _app.StartAsync();
        Address = _app.Urls.Single();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
