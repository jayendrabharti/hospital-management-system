namespace SmartHospital.Domain.Scheduling;

/// <summary>Conversions between stored UTC instants and a hospital's local wall-clock time.</summary>
public static class HospitalTime
{
    public static TimeZoneInfo Zone(string timeZoneId) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone) ? zone : TimeZoneInfo.Utc;

    public static DateTime ToLocal(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    public static DateTime ToLocal(DateTime utc, string timeZoneId) => ToLocal(utc, Zone(timeZoneId));

    public static DateOnly LocalDate(DateTime utc, TimeZoneInfo zone) => DateOnly.FromDateTime(ToLocal(utc, zone));

    /// <summary>Returns false for wall-clock times that do not exist (skipped by a DST change).</summary>
    public static bool TryToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone, out DateTime utc)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            utc = default;
            return false;
        }

        utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        return true;
    }

    /// <summary>The UTC range [start, end) that covers the local dates from..to inclusive.</summary>
    public static (DateTime StartUtc, DateTime EndUtc) UtcRange(DateOnly from, DateOnly to, TimeZoneInfo zone) =>
        (StartOfDayUtc(from, zone), StartOfDayUtc(to.AddDays(1), zone));

    private static DateTime StartOfDayUtc(DateOnly date, TimeZoneInfo zone)
    {
        // Midnight itself can fall in a DST gap; walk forward to the first valid time.
        var time = TimeOnly.MinValue;
        DateTime utc;
        while (!TryToUtc(date, time, zone, out utc)) time = time.AddMinutes(30);
        return utc;
    }
}
