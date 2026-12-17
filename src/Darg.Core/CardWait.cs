using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public enum UntilKind { None, Date, Installed, Text }

public sealed record WaitUntil(UntilKind Kind, string Text, DateTime? Date = null, string? Commit = null, int Days = 0)
{
    public static WaitUntil None { get; } = new(UntilKind.None, "");
}

public enum WaitAction { ToBacklog, Clear, SetUntil }

public sealed record WaitStep(BoardCard Card, WaitAction Action, string Why, string? Until = null);

public static class CardWait
{
    public const string Field = "Blocked", UntilField = "Blocked until";

    static readonly Regex DatePattern = new(@"^(\d{4}-\d{2}-\d{2})(?:[ T](\d{1,2}:\d{2}))?\b");
    static readonly Regex InstalledPattern = new(@"^installed\s+([0-9a-f]{7,40})\b(?:\s*\+\s*(\d+)\s*days?\b)?", RegexOptions.IgnoreCase);

    public static WaitUntil ParseUntil(string? value)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) return WaitUntil.None;
        if (DatePattern.Match(v) is { Success: true } d
            && DateTime.TryParseExact(d.Groups[2].Success ? $"{d.Groups[1].Value} {d.Groups[2].Value.PadLeft(5, '0')}" : d.Groups[1].Value,
                d.Groups[2].Success ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new WaitUntil(UntilKind.Date, v, Date: date);
        if (InstalledPattern.Match(v) is { Success: true } i)
            return new WaitUntil(UntilKind.Installed, v, Commit: i.Groups[1].Value.ToLowerInvariant(),
                Days: i.Groups[2].Success ? int.Parse(i.Groups[2].Value, CultureInfo.InvariantCulture) : 0);
        return new WaitUntil(UntilKind.Text, v);
    }

    public static string OneLine(string? text) => Regex.Replace(text ?? "", @"\s+", " ").Trim();

    public static string Chip(string reason, int max = 60)
    {
        var r = OneLine(reason);
        return "blocked: " + (r.Length > max ? r[..(max - 1)].TrimEnd() + "…" : r);
    }

    public static string Text(string reason, string? until) =>
        $"Blocked: {OneLine(reason)}" + (string.IsNullOrWhiteSpace(until) ? "" : $" (until {OneLine(until)})");

    public static DateTime? EndsAt(WaitUntil until, Func<string, DateTime?> installedSince) => until.Kind switch
    {
        UntilKind.Date => until.Date,
        UntilKind.Installed when installedSince(until.Commit!) is { } since => until.Days == 0 ? since : since.Date.AddDays(until.Days),
        _ => null,
    };

    public static IReadOnlyList<WaitStep> Sweep(IEnumerable<BoardCard> cards, DateTime now, Func<string, bool> agentOn,
        Func<string, DateTime?> installedSince)
    {
        var steps = new List<WaitStep>();
        foreach (var c in cards.DistinctBy(c => c.Card.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (c.Card.Blocked is not { } reason || c.Done) continue;
            var until = ParseUntil(c.Card.BlockedUntil);
            if (EndsAt(until, installedSince) is { } end)
            {
                if (now >= end) { steps.Add(new WaitStep(c, WaitAction.Clear, $"its wait ended {end:yyyy-MM-dd HH:mm} ({until.Text})")); continue; }
                if (until.Kind == UntilKind.Installed)
                    steps.Add(new WaitStep(c, WaitAction.SetUntil, $"the installed copy holds {until.Commit}",
                        $"{end:yyyy-MM-dd} (installed copy has {until.Commit} since {installedSince(until.Commit!):yyyy-MM-dd}; was: {until.Text})"));
            }
            if (!c.Column.Equals("Backlog", StringComparison.OrdinalIgnoreCase) && !agentOn(c.Card.Id))
                steps.Add(new WaitStep(c, WaitAction.ToBacklog, $"blocked: {OneLine(reason)}"));
        }
        return steps;
    }

    public static IReadOnlyList<string> Apply(IFileStore files, IEnumerable<WaitStep> steps, Func<string, string?> boardFolder)
    {
        var done = new List<string>();
        foreach (var s in steps)
        {
            if (boardFolder(s.Card.Board) is not { } folder) continue;
            try
            {
                switch (s.Action)
                {
                    case WaitAction.Clear: BoardStore.ClearBlocked(files, folder, s.Card.Card.Id); done.Add($"{s.Card.Card.Id} unblocked: {s.Why}"); break;
                    case WaitAction.SetUntil: BoardStore.SetBlocked(files, folder, s.Card.Card.Id, s.Card.Card.Blocked!, s.Until, move: false); break;
                    case WaitAction.ToBacklog: BoardStore.Move(files, folder, s.Card.Card.Id, Board.Backlog); done.Add($"{s.Card.Card.Id} back to the backlog, {s.Why}"); break;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { }
        }
        return done;
    }

    public static string Rules(string file) =>
        $"If this card can't be worked yet for a reason that isn't another card (it waits on a date, a release, something being installed or running for a while, a person outside Darg), don't leave it sitting in its column: add a line `- **{Field}:** <why, in a sentence>` among its properties in {file} (after Labels), and, when you can say when the wait ends, a line `- **{UntilField}:** <when>` written as a date (`2026-12-06`), as `installed <commit> + <n> days` when it waits on the installed copy of Darg holding a commit, or else in words. Then stop without moving the card: Darg puts it back in the backlog, leaves it out of Work All and queues, and clears the block itself once a date or installed wait is over. Write no report for it.";

    public static IReadOnlyList<string> PromptLines(string reason, string? until) =>
    [
        $"This card is marked blocked: {OneLine(reason)}" + (string.IsNullOrWhiteSpace(until) ? "." : $" (until {OneLine(until)})."),
        "It was started anyway. If the wait is over, take the Blocked lines out of the card and carry on; if it still holds, say so and stop.",
    ];
}

public sealed record InstalledPlaces(string RecordFile, IReadOnlyList<string> ShortcutFolders, string StandardFolder)
{
    public static InstalledPlaces Machine => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Darg", "installed-copy.txt"),
        [Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)],
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Darg"));
}

public static class InstalledCopy
{
    public static string? Folder(InstalledPlaces? at = null)
    {
        at ??= InstalledPlaces.Machine;
        var mine = Updater.InstallFolder;
        if (Published(mine)) return mine;
        if (Environment.GetEnvironmentVariable("DARG_INSTALL") is { } env && HasDarg(env)) return env;
        if (Recorded(at) is { } recorded && Published(recorded)) return recorded;
        foreach (var dir in at.ShortcutFolders)
            if (!string.IsNullOrWhiteSpace(dir) && ShortcutTarget(Path.Combine(dir, "Darg.lnk")) is { } exe
                && Path.GetDirectoryName(exe) is { } f && Published(f)) return f;
        return HasDarg(at.StandardFolder) ? at.StandardFolder : null;
    }

    static bool HasDarg(string folder) => !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, "Darg.Desktop.dll"));
    static bool Published(string folder) => HasDarg(folder) && File.Exists(Path.Combine(folder, Updater.SourceFile));

    static string? Recorded(InstalledPlaces at)
    {
        try
        {
            return File.Exists(at.RecordFile) && File.ReadAllText(at.RecordFile).Trim() is { Length: > 0 } text
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(text)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    public static bool NoteThisCopy(string? folder = null, InstalledPlaces? at = null)
    {
        at ??= InstalledPlaces.Machine;
        var mine = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder ?? Updater.InstallFolder));
        if (!Published(mine)) return false;
        if (string.Equals(Recorded(at), mine, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(at.RecordFile)!);
            File.WriteAllText(at.RecordFile, mine + Environment.NewLine);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? ShortcutTarget(string lnk)
    {
        try
        {
            if (!File.Exists(lnk)) return null;
            var b = File.ReadAllBytes(lnk);
            if (b.Length < 0x4C || BitConverter.ToInt32(b, 0) != 0x4C) return null;
            var flags = BitConverter.ToUInt32(b, 0x14);
            var p = 0x4C;
            if ((flags & 0x1) != 0) p += 2 + BitConverter.ToUInt16(b, p);
            if ((flags & 0x2) == 0 || p + 0x1C > b.Length) return null;
            var headerSize = BitConverter.ToInt32(b, p + 4);
            if ((BitConverter.ToUInt32(b, p + 8) & 0x1) == 0) return null;
            string Part(int ansiAt, int unicodeAt)
            {
                if (headerSize >= 0x24 && BitConverter.ToInt32(b, p + unicodeAt) is > 0 and var u)
                {
                    int start = p + u, end = start;
                    while (end + 1 < b.Length && (b[end] != 0 || b[end + 1] != 0)) end += 2;
                    return System.Text.Encoding.Unicode.GetString(b, start, end - start);
                }
                if (BitConverter.ToInt32(b, p + ansiAt) is not (> 0 and var a)) return "";
                var from = p + a;
                var stop = Array.IndexOf(b, (byte)0, from);
                return System.Text.Encoding.Latin1.GetString(b, from, (stop < 0 ? b.Length : stop) - from);
            }
            var path = Part(0x10, 0x1C) + Part(0x18, 0x20);
            return path.Length > 0 ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static (string Commit, DateTime Built)? Build(string folder)
    {
        try
        {
            var dll = Path.Combine(folder, "Darg.Desktop.dll");
            if (!File.Exists(dll)) return null;
            var version = FileVersionInfo.GetVersionInfo(dll).ProductVersion ?? "";
            var plus = version.IndexOf('+');
            if (plus < 0 || !Regex.IsMatch(version[(plus + 1)..], "^[0-9a-f]{7,40}$")) return null;
            return (version[(plus + 1)..], File.GetLastWriteTime(dll));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static DateTime? Since(string commit, IEnumerable<string> repos, string? folder = null, InstalledPlaces? at = null)
    {
        if ((folder ?? Folder(at)) is not { } f || Build(f) is not { } build) return null;
        foreach (var repo in repos)
            if (Contains(repo, build.Commit, commit) is { } has) return has ? build.Built : null;
        return null;
    }

    public static bool? Contains(string repo, string tip, string commit)
    {
        var r = GitRunner.Default.Run(repo, TimeSpan.FromSeconds(10), "merge-base", "--is-ancestor", commit, tip);
        if (r.TimedOut) return null;
        return r.Code switch { 0 => true, 1 => false, _ => null };
    }
}
