namespace Darg.Core.Platform;

public static class LogKeep
{
    public const long Cap = 2_000_000;
    public const int KeepDays = 8;
    public const long TotalCap = 100_000_000;

    public static void Append(IFileStore files, string file, string text, DateTime? now = null, long cap = Cap, long totalCap = TotalCap, TimeProvider? time = null)
    {
        if (files.Exists(file) && files.Stamp(file).Length > cap)
        {
            var at = now ?? (time ?? TimeProvider.System).GetLocalNow().DateTime;
            Roll(files, file, at);
            Prune(files, file, at, totalCap);
        }
        files.AppendAllText(file, text);
    }

    static void Roll(IFileStore files, string file, DateTime now)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var stem = Path.GetFileNameWithoutExtension(file);
        var to = Path.Combine(dir, $"{stem}.{now:yyyyMMdd-HHmmss}.old.log");
        for (var n = 2; files.Exists(to); n++) to = Path.Combine(dir, $"{stem}.{now:yyyyMMdd-HHmmss}-{n}.old.log");
        files.Move(file, to, false);
    }

    static void Prune(IFileStore files, string file, DateTime now, long totalCap)
    {
        var rolled = Rolled(files, file).Select(p => (Path: p, Length: files.Stamp(p).Length, Written: files.LastWriteTime(p))).ToList();
        var total = rolled.Sum(r => r.Length);
        foreach (var r in rolled)
        {
            var young = now - r.Written < TimeSpan.FromDays(KeepDays);
            if (young && total <= totalCap) continue;
            try { files.Delete(r.Path); total -= r.Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static IReadOnlyList<string> Rolled(IFileStore files, string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var stem = Path.GetFileNameWithoutExtension(file);
        var dated = files.Files(dir, $"{stem}.*.old.log").OrderBy(p => p, StringComparer.Ordinal);
        var legacy = Path.Combine(dir, $"{stem}.old.log");
        return (files.Exists(legacy) ? new[] { legacy } : []).Concat(dated).ToList();
    }

    public static IReadOnlyList<string> All(IFileStore files, string file) => files.Exists(file) ? [.. Rolled(files, file), file] : Rolled(files, file);
}
