using System.Globalization;
using Custodia.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Custodia.ApiTests;

public sealed class CalendarTests
{
    private sealed class At(string time) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture);
    }

    private static DateOnly Today(string utc, string? zone) => OrganisationCalendar.From(new At(utc),
        new ConfigurationBuilder().AddInMemoryCollection([new("Organisation:TimeZone", zone)]).Build()).Today;

    [Fact]
    public void Today_is_the_customers_date_not_utc()
    {
        Assert.Equal(new DateOnly(2026, 12, 24), Today("2026-12-23T22:00:00Z", "Australia/Adelaide"));
        Assert.Equal(new DateOnly(2026, 12, 23), Today("2026-12-24T02:00:00Z", "America/New_York"));
        Assert.Equal(new DateOnly(2026, 12, 23), Today("2026-12-23T22:00:00Z", null));
        var adelaide = OrganisationCalendar.From(new At("2026-12-23T22:00:00Z"), new ConfigurationBuilder().AddInMemoryCollection([new("Organisation:TimeZone", "Australia/Adelaide")]).Build());
        // Daylight saving applies in December and not in June.
        Assert.Equal(TimeSpan.FromHours(10.5), adelaide.StartOf(new DateOnly(2026, 12, 24)).Offset);
        Assert.Equal(TimeSpan.FromHours(9.5), adelaide.StartOf(new DateOnly(2026, 6, 24)).Offset);
        Assert.Throws<TimeZoneNotFoundException>(() => Today("2026-12-23T22:00:00Z", "Mars/Base"));
    }
}
