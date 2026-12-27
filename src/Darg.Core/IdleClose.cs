using System.Globalization;
namespace Darg.Core.Agents;

public static class IdleClose
{
    public const int DefaultMinutes = 10;

    static TimeSpan? _limit;

    public static TimeSpan Limit
    {
        get
        {
            return _limit ?? TimeSpan.FromMinutes(DefaultMinutes);
        }
        set { _limit = value; }
    }

    public static void Load(string instanceFolder, IFileStore files) => Load(AppSettings.Load(instanceFolder, files));

    public static void Load(AppSettings settings)
    {
        _limit = TimeSpan.FromMinutes(Math.Max(0, settings.IdleCloseMinutes));
    }

    public static int Minutes => (int)Math.Round(Limit.TotalMinutes);

    public const int MaxMinutes = 24 * 60;

    public static string? Set(int minutes, string instanceFolder, IFileStore files)
    {
        minutes = Math.Clamp(minutes, 0, MaxMinutes);
        Limit = TimeSpan.FromMinutes(minutes);
        var settings = AppSettings.Load(instanceFolder, files);
        if (settings.IdleCloseMinutes == minutes) return null;
        settings.IdleCloseMinutes = minutes;
        return settings.Save(instanceFolder, files);
    }

    public static int? Parse(string? text)
    {
        var t = text?.Trim().ToLowerInvariant() ?? "";
        if (t.EndsWith(" minutes", StringComparison.Ordinal)) t = t[..^8].Trim();
        else if (t.EndsWith(" min", StringComparison.Ordinal)) t = t[..^4].Trim();
        if (t is "never" or "off" or "none") return 0;
        return int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    public static string Words(int minutes) => minutes <= 0 ? "never" : $"after {minutes} {(minutes == 1 ? "minute" : "minutes")}";
}
