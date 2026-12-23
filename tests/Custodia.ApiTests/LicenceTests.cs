using System.Text;
using System.Text.Json;
using Custodia.Infrastructure.Licensing;
using Xunit;

namespace Custodia.ApiTests;

public sealed class LicenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
    private static readonly LicenceVerifier Verifier = new([TestLicences.Key]);

    private static byte[] With(int? seats, params (string Key, object? Value)[] changes)
    {
        var claims = TestLicences.Claims(seats);
        foreach (var (key, value) in changes) claims[key] = value;
        return TestLicences.Sign(JsonSerializer.Serialize(claims));
    }

    private static string Problem(byte[] licence) => Assert.Throws<LicenceException>(() => Verifier.Verify(licence, Now)).Message;

    [Fact]
    public void Valid_licences_give_their_seats()
    {
        Assert.Equal(25, Verifier.Verify(TestLicences.Create(25), Now).MaxConcurrentUsers);
        Assert.Null(Verifier.Verify(TestLicences.Create(null), Now).MaxConcurrentUsers);
    }

    [Fact]
    public void Changed_seat_count_is_rejected()
    {
        var text = Encoding.UTF8.GetString(TestLicences.Create(5));
        var payload = JsonDocument.Parse(text).RootElement.GetProperty("payload").GetString()!;
        var other = JsonDocument.Parse(TestLicences.Create(500)).RootElement.GetProperty("payload").GetString()!;
        Assert.Contains("not signed", Problem(Encoding.UTF8.GetBytes(text.Replace(payload, other))));
    }

    [Fact]
    public void Untrusted_key_is_rejected() =>
        Assert.Throws<LicenceException>(() => new LicenceVerifier([]).Verify(TestLicences.Create(5), Now));

    [Fact]
    public void Signature_made_for_another_document_type_is_rejected() =>
        Assert.Contains("not signed", Problem(TestLicences.Sign(JsonSerializer.Serialize(TestLicences.Claims(5)), "repass-license-v1")));

    [Fact]
    public void Wrong_product_major_or_schema_is_rejected()
    {
        Assert.Contains("different product", Problem(With(5, ("productId", "cursedelete"))));
        Assert.Contains("Custodia 2", Problem(With(5, ("majorVersion", 2))));
        Assert.Contains("newer version", Problem(With(5, ("schemaVersion", 2))));
    }

    [Fact]
    public void Missing_seat_count_never_means_unlimited()
    {
        Assert.Contains("not valid", Problem(With(5, ("maxConcurrentUsers", null))));
        Assert.Contains("not valid", Problem(With(5, ("maxConcurrentUsers", 0))));
        Assert.Contains("damaged", Problem(With(5, ("surprise", true))));
    }

    [Fact]
    public void Trial_works_until_it_expires()
    {
        byte[] Trial(string end) => With(5, ("edition", "trial"), ("perpetual", false), ("expiresAt", end));
        Assert.Equal(5, Verifier.Verify(Trial("2026-12-24T00:00:00Z"), Now).MaxConcurrentUsers);
        Assert.Contains("expired", Problem(Trial("2026-12-22T00:00:00Z")));
        Assert.Contains("not valid", Problem(With(5, ("perpetual", false))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("not json")]
    public void Rubbish_is_rejected_cleanly(string text) => Assert.Contains("damaged", Problem(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Normal_builds_trust_no_demo_key() => Assert.False(TrustedKeys.IsDemoBuild);
}
