using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Custodia.Infrastructure.Licensing;

namespace Custodia.ApiTests;

/// <summary>Signs licences with a key that exists only for this test run.</summary>
public static class TestLicences
{
    private static readonly ECDsa Signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public static readonly TrustedKey Key = new("test", Convert.ToBase64String(Signer.ExportSubjectPublicKeyInfo()));

    public static Dictionary<string, object?> Claims(int? seats) => new()
    {
        ["schemaVersion"] = 1, ["licenseId"] = "lic_test", ["customerId"] = "cus_test", ["productId"] = "custodia", ["majorVersion"] = 1,
        ["edition"] = seats is null ? "enterprise" : "business", ["organisation"] = "Test Pty Ltd",
        ["issuedAt"] = "2026-12-01T00:00:00Z", ["perpetual"] = true, ["maxConcurrentUsers"] = seats,
    };

    public static byte[] Create(int? seats) => Sign(JsonSerializer.Serialize(Claims(seats)));

    public static byte[] Sign(string claims, string signedFormat = LicenceVerifier.Format)
    {
        var payload = Encoding.UTF8.GetBytes(claims);
        byte[] signed = [.. Encoding.UTF8.GetBytes(signedFormat), 0x0A, .. payload];
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = LicenceVerifier.Format, payload = Base64Url.EncodeToString(payload),
            signatures = new[] { new { signatureAlgorithm = LicenceVerifier.Algorithm, keyId = "test", signature = Base64Url.EncodeToString(
                Signer.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) } },
        });
    }
}
