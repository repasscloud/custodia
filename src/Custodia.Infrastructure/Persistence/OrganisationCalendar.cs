using Microsoft.Extensions.Configuration;

namespace Custodia.Infrastructure.Persistence;

/// <summary>
/// The customer's own date. Due dates and "today" use it, because in UTC an Australian morning is still yesterday.
/// </summary>
public sealed class OrganisationCalendar(TimeProvider clock, TimeZoneInfo zone)
{
    public DateTime Now => TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime;
    public DateTimeOffset ToLocal(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, zone);
    public DateTimeOffset StartOf(DateOnly day)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new(midnight, zone.GetUtcOffset(midnight));
    }
    public DateOnly Today => DateOnly.FromDateTime(Now);

    /// <summary>Reads Organisation:TimeZone, such as Australia/Adelaide. An unknown name stops startup rather than giving wrong dates.</summary>
    public static OrganisationCalendar From(TimeProvider clock, IConfiguration configuration) =>
        new(clock, configuration["Organisation:TimeZone"] is { Length: > 0 } id ? TimeZoneInfo.FindSystemTimeZoneById(id) : TimeZoneInfo.Utc);
}
