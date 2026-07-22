namespace GRC.Web.Services;

/// <summary>
/// The system's display timezone: Kuwait — Arab Standard Time, UTC+3, no daylight saving.
/// Everything is STORED in UTC (unchanged — correct practice); only server-rendered display strings
/// (PDFs, Excel headers, verify page) convert through here. The SPA already shows browser-local time.
/// </summary>
public static class AppTime
{
    public const string Label = "Kuwait";
    public static readonly TimeZoneInfo Zone = Resolve();

    private static TimeZoneInfo Resolve()
    {
        foreach (var id in new[] { "Arab Standard Time", "Asia/Kuwait" })  // Windows ID first, IANA fallback
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { /* try next */ }
        return TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "Kuwait (+3)", "Kuwait (+3)");
    }

    public static DateTime Local(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public static string Fmt(DateTime utc, string format = "dd-MMM-yyyy HH:mm") => Local(utc).ToString(format);
    public static string FmtLong(DateTime utc) => Local(utc).ToString("dd-MMM-yyyy HH:mm") + " (Kuwait)";
}
