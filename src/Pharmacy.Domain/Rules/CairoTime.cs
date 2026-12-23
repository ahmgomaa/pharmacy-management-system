namespace Pharmacy.Domain.Rules;

/// <summary>
/// The pharmacy's business day is Cairo's, not the server's UTC day. Expiry checks, document numbering,
/// report windows and the printed date all have to agree on which day it is at the counter.
/// </summary>
public static class CairoTime
{
    public const string TimeZoneId = "Africa/Cairo";

    private static readonly TimeZoneInfo Zone = Resolve();

    public static DateTimeOffset Now => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone);

    public static DateOnly Today => DateOnly.FromDateTime(Now.DateTime);

    /// <summary>
    /// A stored instant as the pharmacy's wall clock reads it. The machine's own zone is not the pharmacy's:
    /// a terminal set to UTC showed a payment taken at 00:36 Cairo as the previous day.
    /// </summary>
    public static DateTime AsPharmacyTime(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone).DateTime;

    /// <summary>The pharmacy's day a stored instant fell on.</summary>
    public static DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(AsPharmacyTime(moment));

    public static DateTimeOffset StartOfDayUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static TimeZoneInfo Resolve()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                // Windows ships the same zone under its Windows id.
                return TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeZoneInfo.CreateCustomTimeZone(TimeZoneId, TimeSpan.FromHours(2), TimeZoneId, TimeZoneId);
            }
        }
    }
}
