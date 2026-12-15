using System.Globalization;
namespace Darg.Core.Agents;

/// <summary>How long an agent may sit idle before Darg gives its claude process back (WOR-0209). Each process holds about
/// 0.5 GB and its MCP servers about 1 GB more (WOR-0207); the agent stays listed and a message resumes it with --resume.
/// Set in <c>settings.json</c> as <c>idleCloseMinutes</c> (0 never closes one).</summary>
public static class IdleClose
{
    public const int DefaultMinutes = 10;

    static TimeSpan? _limit;
    static bool _loaded;

    /// <summary>The idle time that closes an agent's session; <see cref="TimeSpan.Zero"/> means never.</summary>
    public static TimeSpan Limit
    {
        get
        {
            return _limit ?? TimeSpan.FromMinutes(DefaultMinutes);
        }
        set { _limit = value; _loaded = true; }
    }

    /// <summary>Read the instance's setting (again); the app does this as it starts.</summary>
    public static void Load(string instanceFolder) => Load(AppSettings.Load(instanceFolder));

    /// <summary>Take the setting from settings already read (PER-0007: a synced change).</summary>
    public static void Load(AppSettings settings)
    {
        _limit = TimeSpan.FromMinutes(Math.Max(0, settings.IdleCloseMinutes));
        _loaded = true;
    }

    /// <summary>The limit in whole minutes, as Settings shows it (0: never).</summary>
    public static int Minutes => (int)Math.Round(Limit.TotalMinutes);

    /// <summary>The most minutes Settings takes: a day.</summary>
    public const int MaxMinutes = 24 * 60;

    /// <summary>Set the limit and save it to settings.json (WOR-0291); null when saved, else why it wasn't (it holds for this
    /// run all the same). Minutes outside 0 to <see cref="MaxMinutes"/> are brought inside.</summary>
    public static string? Set(int minutes, string instanceFolder)
    {
        minutes = Math.Clamp(minutes, 0, MaxMinutes);
        Limit = TimeSpan.FromMinutes(minutes);
        var settings = AppSettings.Load(instanceFolder);
        if (settings.IdleCloseMinutes == minutes) return null;
        settings.IdleCloseMinutes = minutes;
        return settings.Save(instanceFolder);
    }

    /// <summary>Minutes as typed ("10", "0", "never", "off"), or null when it isn't a whole number of minutes.</summary>
    public static int? Parse(string? text)
    {
        var t = text?.Trim().ToLowerInvariant() ?? "";
        if (t.EndsWith(" minutes", StringComparison.Ordinal)) t = t[..^8].Trim();
        else if (t.EndsWith(" min", StringComparison.Ordinal)) t = t[..^4].Trim();
        if (t is "never" or "off" or "none") return 0;
        return int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    /// <summary>The limit in words: "after 10 minutes", "never".</summary>
    public static string Words(int minutes) => minutes <= 0 ? "never" : $"after {minutes} {(minutes == 1 ? "minute" : "minutes")}";
}
