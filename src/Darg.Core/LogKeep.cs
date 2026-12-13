namespace Darg.Core.Platform;

/// <summary>WOR-0425: how stalls.log, perf.log and agents.log roll over. A log past <see cref="Cap"/> is renamed to
/// <c>name.yyyyMMdd-HHmmss.old.log</c> and a new one starts; rolled files are kept while they are younger than
/// <see cref="KeepDays"/>, whatever their size (so a week stays readable at a dozen agents' rate, when one file had
/// held 15 hours), and older ones are deleted; a hard <see cref="TotalCap"/> on the rolled files together drops the oldest first. The one
/// <c>name.old.log</c> older builds kept is read as the oldest and aged out the same way.</summary>
public static class LogKeep
{
    public const long Cap = 2_000_000;
    public const int KeepDays = 8;
    public const long TotalCap = 100_000_000;

    /// <summary>Appends <paramref name="text"/> to <paramref name="file"/>, rolling it over first when it is past the cap.</summary>
    public static void Append(string file, string text, DateTime? now = null, long cap = Cap, long totalCap = TotalCap)
    {
        var f = new FileInfo(file);
        if (f.Exists && f.Length > cap)
        {
            var at = now ?? DateTime.Now;
            Roll(file, at);
            Prune(file, at, totalCap);
        }
        File.AppendAllText(file, text);
    }

    static void Roll(string file, DateTime now)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var stem = Path.GetFileNameWithoutExtension(file);
        var to = Path.Combine(dir, $"{stem}.{now:yyyyMMdd-HHmmss}.old.log");
        for (var n = 2; File.Exists(to); n++) to = Path.Combine(dir, $"{stem}.{now:yyyyMMdd-HHmmss}-{n}.old.log");
        File.Move(file, to);
    }

    static void Prune(string file, DateTime now, long totalCap)
    {
        var rolled = Rolled(file).Select(p => new FileInfo(p)).ToList(); // oldest first
        var total = rolled.Sum(r => r.Length);
        foreach (var r in rolled)
        {
            var young = now - r.LastWriteTime < TimeSpan.FromDays(KeepDays);
            if (young && total <= totalCap) continue;
            try { var len = r.Length; r.Delete(); total -= len; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The rolled files of a log, oldest first (the legacy <c>name.old.log</c> first of all).</summary>
    public static IReadOnlyList<string> Rolled(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var stem = Path.GetFileNameWithoutExtension(file);
        if (!Directory.Exists(dir)) return [];
        var dated = Directory.GetFiles(dir, $"{stem}.*.old.log").OrderBy(p => p, StringComparer.Ordinal);
        var legacy = Path.Combine(dir, $"{stem}.old.log");
        return (File.Exists(legacy) ? new[] { legacy } : []).Concat(dated).ToList();
    }

    /// <summary>Every kept file of a log in time order: the rolled ones, then the current.</summary>
    public static IReadOnlyList<string> All(string file) => File.Exists(file) ? [.. Rolled(file), file] : Rolled(file);
}
