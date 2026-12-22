namespace Pharmacy.IntegrationTests;

/// <summary>
/// The pharmacy's business date, which is the date in Cairo - not the UTC date and not whatever the
/// test machine's clock says. The two differ for two or three hours around midnight, and a test that
/// seeds "today" from UTC then fails at 00:30 Cairo is a test bug, not a product one.
/// </summary>
internal static class BusinessDate
{
    private static readonly TimeZoneInfo Cairo = FindCairo();

    public static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Cairo));

    private static TimeZoneInfo FindCairo()
    {
        foreach (var id in new[] { "Africa/Cairo", "Egypt Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.Utc;
    }
}
