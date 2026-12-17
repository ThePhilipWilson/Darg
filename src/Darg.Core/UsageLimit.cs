using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public static partial class UsageLimit
{
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Unknown = TimeSpan.FromMinutes(30);

    public static bool IsLimit(string? text) => text is { Length: > 0 } && LimitText().IsMatch(text);

    public static bool StoppedByLimit(bool isError, string? turnText, bool rejectedEvent, string? lastReply) =>
        isError && (rejectedEvent || IsLimit(turnText) || IsLimit(lastReply));

    public static DateTimeOffset? ResetFrom(string? text, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var epoch = EpochReset().Match(text);
        if (epoch.Success && long.TryParse(epoch.Groups[1].Value, out var secs)) return DateTimeOffset.FromUnixTimeSeconds(secs);

        var m = ClockReset().Match(text);
        if (!m.Success) return null;
        var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        if (m.Groups["ap"].Success)
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (m.Groups["ap"].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        }
        if (hour > 23 || minute > 59) return null;

        var zone = m.Groups["tz"].Success ? Zone(m.Groups["tz"].Value.Trim()) : TimeZoneInfo.Local;
        var there = TimeZoneInfo.ConvertTime(now, zone);
        DateTime at;
        if (m.Groups["mon"].Success)
        {
            if (!DateTime.TryParseExact(m.Groups["mon"].Value[..3], "MMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var mon)) return null;
            var day = int.Parse(m.Groups["day"].Value, CultureInfo.InvariantCulture);
            if (day > DateTime.DaysInMonth(there.Year, mon.Month)) return null;
            at = new DateTime(there.Year, mon.Month, day, hour, minute, 0);
            if (at < there.DateTime.AddDays(-2)) at = at.AddYears(1);
        }
        else
        {
            at = there.Date.AddHours(hour).AddMinutes(minute);
            if (at <= there.DateTime) at = at.AddDays(1);
        }
        return new DateTimeOffset(at, zone.GetUtcOffset(at));
    }

    public static DateTimeOffset ContinueAt(DateTimeOffset? reported, string? text, DateTimeOffset now) =>
        reported is { } r && r > now.AddDays(-1) ? r + Margin
        : ResetFrom(text, now) is { } t ? t + Margin
        : now + Unknown;

    public static bool CarriesOnByItself(bool sentAtReset, bool inFlow, bool autoContinue) => sentAtReset || inFlow || autoContinue;

    static TimeZoneInfo Zone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Local; }
    }

    [GeneratedRegex(@"hit your [\w -]*limit|usage limit|limit reached|out of (extra )?usage", RegexOptions.IgnoreCase)]
    private static partial Regex LimitText();

    [GeneratedRegex(@"limit reached\|(\d{9,11})", RegexOptions.IgnoreCase)]
    private static partial Regex EpochReset();

    [GeneratedRegex(@"resets\s+(?:at\s+)?(?:(?<mon>[A-Za-z]{3,9})\s+(?<day>\d{1,2})(?:st|nd|rd|th)?,?\s+(?:at\s+)?)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>am|pm)?(?:\s*\((?<tz>[^)]+)\))?", RegexOptions.IgnoreCase)]
    private static partial Regex ClockReset();
}
