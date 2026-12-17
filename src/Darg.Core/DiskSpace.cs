namespace Darg.Core.Platform;

public static class DiskSpace
{
    public const long Gb = 1024L * 1024 * 1024;
    public static long WarnBelow { get; set; } = 20 * Gb;
    public static long HoldBelow { get; set; } = 5 * Gb;

    public static TimeSpan Every { get; set; } = TimeSpan.FromSeconds(30);

    internal static long? FreeOn(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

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

    public static string Line(string drive, long? free) => free is not { } f || f >= WarnBelow ? "" :
        f < HoldBelow
            ? $"⚠ Drive {Name(drive)} has {Show(f)} free: new agents wait to start until there is {Show(HoldBelow)}."
            : $"⚠ Drive {Name(drive)} is nearly full: {Show(f)} free.";

    static string Name(string drive) => drive.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    static string Show(long bytes) => bytes >= Gb ? $"{bytes / (double)Gb:0.#} GB" : $"{bytes / (1024.0 * 1024):0} MB";

    public static string Why(string drive, long free) =>
        $"Waiting: drive {Name(drive)} has only {Show(free)} free. Starts by itself once it has {Show(HoldBelow)}.";
}
