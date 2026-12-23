using Custodia.Domain.Common;
using Custodia.Domain.CustomFields;
using Xunit;

namespace Custodia.UnitTests;

public sealed class CustomFieldTests
{
    private static CustomFieldDefinition Field(CustomFieldType type, params string[] options) =>
        new(Guid.CreateVersion7(), null, "Field", type, options);

    [Theory]
    [InlineData(CustomFieldType.Text, "abc", "abc")]
    [InlineData(CustomFieldType.Integer, "42", "42")]
    [InlineData(CustomFieldType.Decimal, "1.50", "1.5")]
    [InlineData(CustomFieldType.Date, "2026-02-28", "2026-02-28")]
    [InlineData(CustomFieldType.Checkbox, "TRUE", "true")]
    [InlineData(CustomFieldType.Url, "https://example.com/a", "https://example.com/a")]
    [InlineData(CustomFieldType.Currency, "12.5 aud", "12.5 AUD")]
    public void Valid_values_are_normalised(CustomFieldType type, string input, string expected) =>
        Assert.Equal(expected, Field(type).Parse(input).Display);

    [Theory]
    [InlineData(CustomFieldType.Integer, "4.2")]
    [InlineData(CustomFieldType.Decimal, "1,50")]
    [InlineData(CustomFieldType.Date, "2026-02-30")]
    [InlineData(CustomFieldType.Date, "28/02/2026")]
    [InlineData(CustomFieldType.Checkbox, "maybe")]
    [InlineData(CustomFieldType.Url, "javascript:alert(1)")]
    [InlineData(CustomFieldType.Currency, "12.5")]
    [InlineData(CustomFieldType.Reference, "not-an-id")]
    public void Invalid_values_are_rejected(CustomFieldType type, string input) =>
        Assert.Throws<DomainException>(() => Field(type).Parse(input));

    [Fact]
    public void Date_time_is_converted_to_utc_and_needs_an_offset()
    {
        var value = Field(CustomFieldType.DateTime).Parse("2026-12-23T10:30:00+10:30");
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero), value.Instant);
        Assert.Throws<DomainException>(() => Field(CustomFieldType.DateTime).Parse("2026-12-23T10:30:00"));
    }

    [Fact]
    public void Select_accepts_only_its_options()
    {
        var field = Field(CustomFieldType.Select, "Petrol", "Diesel");
        Assert.Equal("Diesel", field.Parse("diesel").Display);
        Assert.Throws<DomainException>(() => field.Parse("Steam"));
        Assert.Throws<DomainException>(() => Field(CustomFieldType.Select));
    }

    [Fact]
    public void Multi_select_removes_duplicates_and_keeps_option_order()
    {
        var field = Field(CustomFieldType.MultiSelect, "A", "B", "C");
        Assert.Equal("A; C", field.Parse("c; a;C").Display);
        Assert.Throws<DomainException>(() => field.Parse("A;Z"));
    }
}
