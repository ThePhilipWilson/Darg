namespace Darg.Core.Platform;

/// <summary>Free space on the drives a project writes to (WOR-0278): its repos' drive and Darg's data drive. Under
/// <see cref="WarnBelow"/> the footer warns, naming the drive; under <see cref="HoldBelow"/> new agents wait to start as if the
/// project's cap were reached, until space returns. The drive filled to 0 on 2026-12-03 and git began failing.</summary>
public static class DiskSpace
{
    public const long Gb = 1024L * 1024 * 1024;
    public static long WarnBelow { get; set; } = 20 * Gb;
    public static long HoldBelow { get; set; } = 5 * Gb;

    /// <summary>How often the app looks again (and starts held agents once space is back).</summary>
    public static TimeSpan Every { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Free bytes on the drive holding a path, or null when unknown. Features read it through <see cref="IMachineReadings"/>.</summary>
    internal static long? FreeOn(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    /// <summary>The lowest free space among the drives of these paths, with the drive's name; null when none can be read.</summary>
    public static (string Drive, long Free)? Lowest(IEnumerable<string> paths, IMachineReadings readings)
    {
        (string, long)? low = null;
        foreach (var p in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (readings.FreeBytes(p) is not { } free) continue;
            var drive = Path.GetPathRoot(Path.GetFullPath(p)) ?? p;
            if (low is null || free < low.Value.Item2) low = (drive, free);
        }
        return low;
    }

    public static bool Holds(long? free) => free is { } f && f < HoldBelow;

    /// <summary>The footer's warning, empty when there is room.</summary>
    public static string Line(string drive, long? free) => free is not { } f || f >= WarnBelow ? "" :
        f < HoldBelow
            ? $"⚠ Drive {Name(drive)} has {Show(f)} free: new agents wait to start until there is {Show(HoldBelow)}."
            : $"⚠ Drive {Name(drive)} is nearly full: {Show(f)} free.";

    static string Name(string drive) => drive.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    static string Show(long bytes) => bytes >= Gb ? $"{bytes / (double)Gb:0.#} GB" : $"{bytes / (1024.0 * 1024):0} MB";

    /// <summary>Why a held agent waits, its activity line.</summary>
    public static string Why(string drive, long free) =>
        $"Waiting: drive {Name(drive)} has only {Show(free)} free. Starts by itself once it has {Show(HoldBelow)}.";
}
