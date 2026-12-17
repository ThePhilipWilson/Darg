namespace Darg.Core.Platform;

public static class LogKeep
{
    public const long Cap = 2_000_000;
    public const int KeepDays = 8;
    public const long TotalCap = 100_000_000;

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
        var rolled = Rolled(file).Select(p => new FileInfo(p)).ToList();
        var total = rolled.Sum(r => r.Length);
        foreach (var r in rolled)
        {
            var young = now - r.LastWriteTime < TimeSpan.FromDays(KeepDays);
            if (young && total <= totalCap) continue;
            try { var len = r.Length; r.Delete(); total -= len; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static IReadOnlyList<string> Rolled(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var stem = Path.GetFileNameWithoutExtension(file);
        if (!Directory.Exists(dir)) return [];
        var dated = Directory.GetFiles(dir, $"{stem}.*.old.log").OrderBy(p => p, StringComparer.Ordinal);
        var legacy = Path.Combine(dir, $"{stem}.old.log");
        return (File.Exists(legacy) ? new[] { legacy } : []).Concat(dated).ToList();
    }

    public static IReadOnlyList<string> All(string file) => File.Exists(file) ? [.. Rolled(file), file] : Rolled(file);
}
