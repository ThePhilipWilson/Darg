using System.Diagnostics;

namespace Darg.Core.Platform;

public static class Copies
{
    public const int DefaultMax = 4;
    public const string MaxVar = "DARG_MAX_COPIES";

    public static int Max(string? setting) => int.TryParse(setting, out var n) ? n : DefaultMax;

    public static bool Exempt(IFileStore files, string exe)
    {
        var dir = Path.GetDirectoryName(exe) ?? "";
        if (files.Exists(Path.Combine(dir, Updater.SourceFile))) return true;
        var p = exe.Replace('\\', '/');
        return p.Contains("/.claude/worktrees/live/", StringComparison.OrdinalIgnoreCase);
    }

    public static string? Refusal(string self, IEnumerable<string> others, int max, Func<string, bool> exempt)
    {
        if (max <= 0 || exempt(self)) return null;
        var counted = others.Where(o => !exempt(o)).ToList();
        if (counted.Count < max) return null;
        var where = string.Join("; ", counted.GroupBy(o => o, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Count() > 1 ? $"{g.Count()} from {g.Key}" : g.Key));
        return $"Darg didn't start: {counted.Count} other debug or QA copies are running already, and at most {max} may run at once " +
               $"({MaxVar}). Close one you have finished with first: {where}";
    }

    public static IReadOnlyList<string> OthersRunning()
    {
        var me = Environment.ProcessId;
        var list = new List<string>();
        foreach (var p in Process.GetProcessesByName("Darg.Desktop"))
            using (p)
            {
                if (p.Id == me) continue;
                try { list.Add(p.MainModule?.FileName ?? "unknown"); }
                catch (Exception) { list.Add("unknown"); }
            }
        return list;
    }
}
