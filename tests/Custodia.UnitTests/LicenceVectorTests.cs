using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Custodia.Infrastructure.Licensing;
using Xunit;

namespace Custodia.UnitTests;

/// <summary>Checks Custodia against licence files made by the licence server, so the two cannot drift apart unnoticed.</summary>
public sealed class LicenceVectorTests
{
    private static readonly JsonElement Vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "seats-test-vectors.json"))).RootElement;
    private static readonly DateTimeOffset Now = Vectors.GetProperty("validateAs").GetProperty("now").GetDateTimeOffset();
    private static readonly LicenceVerifier Verifier = new([new(Text(Vectors.GetProperty("key"), "keyId"), Text(Vectors.GetProperty("key"), "spki"))]);

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;
    private static JsonElement Vector(string name) => Vectors.GetProperty("vectors").EnumerateArray().Single(v => Text(v, "name") == name);
    private static byte[] Licence(JsonElement vector) => Encoding.UTF8.GetBytes(vector.GetProperty("envelope").GetRawText());

    public static TheoryData<string> Names => [.. Vectors.GetProperty("vectors").EnumerateArray().Select(v => Text(v, "name"))];

    [Fact]
    public void Every_file_is_present() => Assert.Equal(22, Names.Count);

    [Theory]
    [MemberData(nameof(Names))]
    public void Licence_server_file_gives_its_expected_result(string name)
    {
        var vector = Vector(name);
        var expect = Text(vector, "expect");
        if (expect == "invalid")
        {
            Assert.Throws<LicenceException>(() => Verifier.Verify(Licence(vector), Now));
            return;
        }
        Assert.Equal("valid", expect);
        var claims = Verifier.Verify(Licence(vector), Now);
        var expected = vector.GetProperty("claims");
        Assert.Equal(Text(expected, "edition"), claims.Edition);
        Assert.Equal(Text(expected, "organisation"), claims.Organisation);
        Assert.Equal(expected.TryGetProperty("maxConcurrentUsers", out var limit) ? limit.GetInt32() : null, claims.MaxConcurrentUsers);
    }

    [Fact]
    public void Normal_build_trusts_only_the_production_key()
    {
        var key = Assert.Single(TrustedKeys.All);
        Assert.Equal("custodia-p256-2026", key.KeyId);
        Assert.NotEqual(Text(Vectors.GetProperty("key"), "spki"), key.PublicKey);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.PublicKey), out _);
        Assert.Equal(ECCurve.NamedCurves.nistP256.Oid.Value, ecdsa.ExportParameters(false).Curve.Oid.Value);
        // The test files are signed with a key anyone can use, so a real build must refuse them.
        Assert.Throws<LicenceException>(() => new LicenceVerifier(TrustedKeys.All).Verify(Licence(Vector("business-25")), Now));
    }

    [Fact]
    public void Trial_stops_at_its_end_while_the_server_is_running()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Licence(Vector("trial-5")));
            var clock = new Clock { Now = Now };
            var provider = new LicenceProvider(Verifier, path, clock);
            var end = provider.Current.Claims!.ExpiresAt!.Value;
            clock.Now = end.AddSeconds(-1);
            Assert.NotNull(provider.Current.Claims);
            clock.Now = end;
            Assert.Null(provider.Current.Claims);
            Assert.Contains("expired", provider.Current.Problem);
        }
        finally { File.Delete(path); }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
