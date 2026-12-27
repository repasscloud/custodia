using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Custodia.Infrastructure.Licensing;

public sealed record TrustedKey(string KeyId, string PublicKey);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LicenceClaims(
    [property: JsonRequired] int SchemaVersion, [property: JsonRequired] string LicenseId, [property: JsonRequired] string CustomerId,
    [property: JsonRequired] string ProductId, [property: JsonRequired] int MajorVersion, [property: JsonRequired] string Edition,
    [property: JsonRequired] string Organisation, [property: JsonRequired] DateTimeOffset IssuedAt, [property: JsonRequired] bool Perpetual,
    DateTimeOffset? ExpiresAt = null, int? MaxConcurrentUsers = null);

public sealed class LicenceException(string message) : Exception(message);

/// <summary>
/// Checks a licence file offline. The envelope and signed bytes follow the central server's repass-license-v1
/// rules, but the format name differs, so neither product can accept the other's licences.
/// See docs/licensing-contract.md.
/// </summary>
public sealed class LicenceVerifier(IReadOnlyList<TrustedKey> trustedKeys)
{
    public const string Format = "repass-seats-v1", Algorithm = "ECDSA-P256-SHA256", ProductId = "custodia";
    public const int MajorVersion = 1, MaxBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = false };

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Envelope([property: JsonRequired] string Format, [property: JsonRequired] string Payload,
        [property: JsonRequired] List<Signature> Signatures);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Signature([property: JsonRequired] string SignatureAlgorithm, [property: JsonRequired] string KeyId,
        [property: JsonPropertyName("signature"), JsonRequired] string Value);

    public LicenceClaims Verify(byte[] file, DateTimeOffset now)
    {
        if (file.Length > MaxBytes) throw new LicenceException("The licence file is too large.");
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(file, Json) ?? throw new JsonException();
            if (envelope.Format != Format) throw new LicenceException("This is not a Custodia shared-server licence.");
            if (envelope.Signatures.Count is 0 or > 8 || envelope.Signatures.DistinctBy(s => s.KeyId).Count() != envelope.Signatures.Count)
                throw new LicenceException("The licence file is damaged.");
            var payload = Base64Url.DecodeFromChars(envelope.Payload);
            // Nothing in the payload is read until a trusted signature over these exact bytes is confirmed.
            if (!envelope.Signatures.Exists(s => IsTrusted(s, payload)))
                throw new LicenceException("The licence was not signed by RePass Cloud, or it has been changed.");
            var claims = JsonSerializer.Deserialize<LicenceClaims>(payload, Json) ?? throw new JsonException();
            Check(claims, now);
            return claims;
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            throw new LicenceException("The licence file is damaged.");
        }
    }

    private bool IsTrusted(Signature signature, byte[] payload)
    {
        // Unknown keys and algorithms are skipped, which is how keys are rotated.
        if (signature.SignatureAlgorithm != Algorithm || trustedKeys.FirstOrDefault(k => k.KeyId == signature.KeyId) is not { } key)
            return false;
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.PublicKey), out _);
        return ecdsa.VerifyData(SignedBytes(payload), Base64Url.DecodeFromChars(signature.Value), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <summary>The format prefix stops a signature made for one kind of document being reused for another.</summary>
    public static byte[] SignedBytes(byte[] payload) => [.. Encoding.UTF8.GetBytes(Format), 0x0A, .. payload];

    private static void Check(LicenceClaims c, DateTimeOffset now)
    {
        if (c.SchemaVersion != 1) throw new LicenceException("This licence needs a newer version of Custodia.");
        if (c.ProductId != ProductId) throw new LicenceException("This licence is for a different product.");
        if (c.MajorVersion != MajorVersion) throw new LicenceException($"This licence is for Custodia {c.MajorVersion}, not {MajorVersion}.");
        var seatsAreValid = c.Edition switch
        {
            "small-business" or "business" or "professional" or "trial" => c.MaxConcurrentUsers is > 0,
            // Unlimited must be explicit in the edition; a missing number elsewhere is an error, never "unlimited".
            "enterprise" => c.MaxConcurrentUsers is null,
            _ => false,
        };
        if (!seatsAreValid || c.Perpetual != c.ExpiresAt is null || string.IsNullOrWhiteSpace(c.Organisation))
            throw new LicenceException("The licence terms are not valid.");
        if (c.ExpiresAt <= now) throw new LicenceException($"The licence expired on {c.ExpiresAt:yyyy-MM-dd}.");
    }
}

public sealed record LicenceState(LicenceClaims? Claims, string? Problem);

/// <summary>Reads the licence file again whenever it changes, so installing one needs no restart.</summary>
public sealed class LicenceProvider(LicenceVerifier verifier, string? path, TimeProvider clock)
{
    private sealed record Cached(DateTime Written, long Length, byte[] Bytes);
    private Cached? _cached;

    public LicenceState Current
    {
        get
        {
            try
            {
                var file = string.IsNullOrWhiteSpace(path) ? null : new FileInfo(path);
                if (file is not { Exists: true }) return new(null, "No licence is installed.");
                if (file.Length > LicenceVerifier.MaxBytes) return new(null, "The licence file is too large.");
                var cached = _cached;
                if (cached is null || cached.Written != file.LastWriteTimeUtc || cached.Length != file.Length)
                    _cached = cached = new(file.LastWriteTimeUtc, file.Length, File.ReadAllBytes(file.FullName));
                // Verified every time because a trial can expire while the server is running.
                return new(verifier.Verify(cached.Bytes, clock.GetUtcNow()), null);
            }
            catch (LicenceException e) { return new(null, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(null, "The licence file could not be read."); }
        }
    }
}

public static class TrustedKeys
{
    /// <summary>
    /// Public halves of the central licence server's signing keys. To replace a key, add the new one and keep the
    /// old: removing a key stops every perpetual licence signed with it. Never add the test key "vector-p256",
    /// whose private half is public. Only builds made with -p:CustodiaDemo=true accept the demo licence.
    /// </summary>
    public static readonly IReadOnlyList<TrustedKey> All =
    [
        new("custodia-p256-2026", "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE1CtWqMc9kzTpsBdi41qJ6Au/PZeax6C7oloYcW8Eq/OowUN2ccdHykIX0kg8RY28oMjkvOnsYB3X5ZpAlcC5jQ=="),
#if CUSTODIA_DEMO
        DemoKey.Value,
#endif
    ];

#if CUSTODIA_DEMO
    public const bool IsDemoBuild = true;
#else
    public const bool IsDemoBuild = false;
#endif
}
