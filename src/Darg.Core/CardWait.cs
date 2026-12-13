using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

/// <summary>What a card's <c>- **Blocked until:**</c> line says will end its wait (WOR-0248), in the shapes Darg can check
/// itself: a date (<c>2026-12-06</c>, or with a time), or the installed copy of Darg holding a commit, optionally for some
/// days (<c>installed 4e76e82 + 7 days</c>). Anything else is a wait only a person or an agent can call over
/// (<see cref="UntilKind.Text"/>): it shows, and never clears by itself.</summary>
public enum UntilKind { None, Date, Installed, Text }

public sealed record WaitUntil(UntilKind Kind, string Text, DateTime? Date = null, string? Commit = null, int Days = 0)
{
    public static WaitUntil None { get; } = new(UntilKind.None, "");
}

/// <summary>What the sweep does to one card (<see cref="CardWait.Sweep"/>).</summary>
public enum WaitAction { ToBacklog, Clear, SetUntil }

public sealed record WaitStep(BoardCard Card, WaitAction Action, string Why, string? Until = null);

/// <summary>A card blocked by something that isn't another card (WOR-0248): its <c>- **Blocked:** reason</c> line, above the
/// description, says why it can't be worked yet, and an optional <c>- **Blocked until:**</c> line when that ends. A blocked
/// card goes back to the backlog (set by hand, through the API, or by an agent that finds it can't start writing the lines),
/// shows its reason on its tile and panel, and Work on, Work All and queues leave it alone, as they do a card with an open
/// Blocked by (<see cref="Blockers.Open"/> counts it). Darg keeps them itself (<see cref="Sweep"/>): a blocked card found
/// outside the backlog with no agent on it is moved back there, and one whose Blocked until has come is cleared, staying in
/// the backlog ready to pick up.</summary>
public static class CardWait
{
    /// <summary>The fields' names, as written in the card file.</summary>
    public const string Field = "Blocked", UntilField = "Blocked until";

    static readonly Regex DatePattern = new(@"^(\d{4}-\d{2}-\d{2})(?:[ T](\d{1,2}:\d{2}))?\b");
    static readonly Regex InstalledPattern = new(@"^installed\s+([0-9a-f]{7,40})\b(?:\s*\+\s*(\d+)\s*days?\b)?", RegexOptions.IgnoreCase);

    /// <summary>A Blocked until value read: a date (anything after it is a note), <c>installed &lt;commit&gt; [+ n days]</c>,
    /// free text, or none.</summary>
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

    /// <summary>A reason or until value as it goes on one line: line breaks and runs of spaces become one space.</summary>
    public static string OneLine(string? text) => Regex.Replace(text ?? "", @"\s+", " ").Trim();

    /// <summary>The words on a tile's chip: "blocked: " and the reason, cut to <paramref name="max"/> characters.</summary>
    public static string Chip(string reason, int max = 60)
    {
        var r = OneLine(reason);
        return "blocked: " + (r.Length > max ? r[..(max - 1)].TrimEnd() + "…" : r);
    }

    /// <summary>The line for a tooltip or the panel: the reason, and when it ends if the card says.</summary>
    public static string Text(string reason, string? until) =>
        $"Blocked: {OneLine(reason)}" + (string.IsNullOrWhiteSpace(until) ? "" : $" (until {OneLine(until)})");

    /// <summary>When a wait ends, as things stand: null while it can't be told yet (free text, the commit not installed, no
    /// until at all). For <c>installed</c>, <paramref name="installedSince"/> gives when the installed copy first held the
    /// commit (null while it doesn't).</summary>
    public static DateTime? EndsAt(WaitUntil until, Func<string, DateTime?> installedSince) => until.Kind switch
    {
        UntilKind.Date => until.Date,
        UntilKind.Installed when installedSince(until.Commit!) is { } since => until.Days == 0 ? since : since.Date.AddDays(until.Days),
        _ => null,
    };

    /// <summary>What Darg does to the project's blocked cards now (pure: the caller writes it). For each card with a Blocked
    /// line that isn't done: its wait over (<see cref="EndsAt"/> come) → cleared; an <c>installed</c> wait whose commit is now
    /// installed but whose days aren't up → its Blocked until rewritten to the date it ends, so the count can't restart if a
    /// newer copy is published meanwhile; outside the backlog with no live agent on it (<paramref name="agentOn"/>; one at work
    /// may still be finishing its turn) → back to the backlog.</summary>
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

    /// <summary>Carry out a sweep's steps on the board files. Returns what was done, a line each, for the status line.</summary>
    public static IReadOnlyList<string> Apply(IEnumerable<WaitStep> steps, Func<string, string?> boardFolder)
    {
        var done = new List<string>();
        foreach (var s in steps)
        {
            if (boardFolder(s.Card.Board) is not { } folder) continue;
            try
            {
                switch (s.Action)
                {
                    case WaitAction.Clear: BoardStore.ClearBlocked(folder, s.Card.Card.Id); done.Add($"{s.Card.Card.Id} unblocked: {s.Why}"); break;
                    case WaitAction.SetUntil: BoardStore.SetBlocked(folder, s.Card.Card.Id, s.Card.Card.Blocked!, s.Until, move: false); break;
                    case WaitAction.ToBacklog: BoardStore.Move(folder, s.Card.Card.Id, Board.Backlog); done.Add($"{s.Card.Card.Id} back to the backlog, {s.Why}"); break;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { }
        }
        return done;
    }

    /// <summary>The rule a card agent's prompt carries: what to do when the card can't be worked yet for a reason that
    /// isn't another card.</summary>
    public static string Rules(string file) =>
        $"If this card can't be worked yet for a reason that isn't another card (it waits on a date, a release, something being installed or running for a while, a person outside Darg), don't leave it sitting in its column: add a line `- **{Field}:** <why, in a sentence>` among its properties in {file} (after Labels), and, when you can say when the wait ends, a line `- **{UntilField}:** <when>` written as a date (`2026-12-06`), as `installed <commit> + <n> days` when it waits on the installed copy of Darg holding a commit, or else in words. Then stop without moving the card: Darg puts it back in the backlog, leaves it out of Work All and queues, and clears the block itself once a date or installed wait is over. Write no report for it.";

    /// <summary>The lines a card agent's prompt carries when it was started on a blocked card anyway.</summary>
    public static IReadOnlyList<string> PromptLines(string reason, string? until) =>
    [
        $"This card is marked blocked: {OneLine(reason)}" + (string.IsNullOrWhiteSpace(until) ? "." : $" (until {OneLine(until)})."),
        "It was started anyway. If the wait is over, take the Blocked lines out of the card and carry on; if it still holds, say so and stop.",
    ];
}

/// <summary>The installed copy of Darg (WOR-0248), for a Blocked until that waits on it holding a commit: which commit it
/// was built from (its exe's product version carries it, <c>1.0.0+&lt;sha&gt;</c>) and since when (its build's write time).</summary>
public static class InstalledCopy
{
    /// <summary>The file naming the installed copy's folder, for copies that don't run from it (the live copy, debug builds):
    /// written by tools/publish.ps1 and by an installed copy as it starts (<see cref="NoteThisCopy"/>). Machine-wide, since a
    /// publish names no instance. Settable for the tests.</summary>
    public static string RecordFile { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Darg", "installed-copy.txt");

    /// <summary>Where tools/publish.ps1 puts its <c>Darg.lnk</c> shortcuts (Start menu and desktop), read for a copy installed
    /// before the record file existed. Settable for the tests.</summary>
    public static IReadOnlyList<string> ShortcutFolders { get; set; } =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
    ];

    /// <summary>The default install folder (tools/publish.ps1's when given no <c>-To</c>). Settable for the tests.</summary>
    public static string StandardFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Darg");

    /// <summary>The installed copy's folder, whichever copy asks (WOR-0248's QA: the live copy found none): this copy's when
    /// it was published (a <c>source.txt</c> beside it), else <c>DARG_INSTALL</c>, else the folder <see cref="RecordFile"/>
    /// names, else the one a <c>Darg.lnk</c> shortcut starts, else the default install folder. Null when none holds a Darg.</summary>
    public static string? Folder()
    {
        var mine = Updater.InstallFolder;
        if (Published(mine)) return mine;
        if (Environment.GetEnvironmentVariable("DARG_INSTALL") is { } env && HasDarg(env)) return env;
        if (Recorded() is { } recorded && Published(recorded)) return recorded;
        foreach (var dir in ShortcutFolders)
            if (!string.IsNullOrWhiteSpace(dir) && ShortcutTarget(Path.Combine(dir, "Darg.lnk")) is { } exe
                && Path.GetDirectoryName(exe) is { } f && Published(f)) return f;
        return HasDarg(StandardFolder) ? StandardFolder : null;
    }

    static bool HasDarg(string folder) => !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, "Darg.Desktop.dll"));
    static bool Published(string folder) => HasDarg(folder) && File.Exists(Path.Combine(folder, Updater.SourceFile));

    /// <summary>The folder <see cref="RecordFile"/> names, as a full path without a trailing separator; null when none.</summary>
    static string? Recorded()
    {
        try
        {
            return File.Exists(RecordFile) && File.ReadAllText(RecordFile).Trim() is { Length: > 0 } text
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(text)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Run as a copy of Darg starts: when it is a published copy (a <c>source.txt</c> beside it), writes its folder
    /// into <see cref="RecordFile"/> unless that already names it, so a copy put in place by ⟳ Update (which runs no
    /// publish.ps1) is found by the others too. Returns whether it wrote.</summary>
    public static bool NoteThisCopy(string? folder = null)
    {
        var mine = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder ?? Updater.InstallFolder));
        if (!Published(mine)) return false;
        if (string.Equals(Recorded(), mine, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecordFile)!);
            File.WriteAllText(RecordFile, mine + Environment.NewLine);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The file a Windows shortcut (.lnk) starts, read from its LinkInfo's local base path (MS-SHLLINK), the
    /// Unicode one when there is one; null when the file isn't there or says none.</summary>
    public static string? ShortcutTarget(string lnk)
    {
        try
        {
            if (!File.Exists(lnk)) return null;
            var b = File.ReadAllBytes(lnk);
            if (b.Length < 0x4C || BitConverter.ToInt32(b, 0) != 0x4C) return null;
            var flags = BitConverter.ToUInt32(b, 0x14);
            var p = 0x4C;
            if ((flags & 0x1) != 0) p += 2 + BitConverter.ToUInt16(b, p); // HasLinkTargetIDList: skip the ID list
            if ((flags & 0x2) == 0 || p + 0x1C > b.Length) return null;   // no HasLinkInfo
            var headerSize = BitConverter.ToInt32(b, p + 4);
            if ((BitConverter.ToUInt32(b, p + 8) & 0x1) == 0) return null; // no VolumeIDAndLocalBasePath
            // the path is LocalBasePath then CommonPathSuffix (Windows splits it: "C:\Users\" + "me\..."), each Unicode when given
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

    /// <summary>The commit a Darg folder was built from, and when (the dll's write time); null when it can't be told.</summary>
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

    /// <summary>When the installed copy first held <paramref name="commit"/>: its build time, when its commit has it (asked of
    /// git in each of <paramref name="repos"/> until one knows both); null when it doesn't, or that can't be told.</summary>
    public static DateTime? Since(string commit, IEnumerable<string> repos, string? folder = null)
    {
        if ((folder ?? Folder()) is not { } f || Build(f) is not { } build) return null;
        foreach (var repo in repos)
            if (Contains(repo, build.Commit, commit) is { } has) return has ? build.Built : null;
        return null;
    }

    /// <summary>Whether <paramref name="tip"/> holds <paramref name="commit"/> in the repo; null when git can't say (either
    /// unknown there, no git).</summary>
    public static bool? Contains(string repo, string tip, string commit)
    {
        try
        {
            var psi = new ProcessStartInfo("git") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "merge-base", "--is-ancestor", commit, tip }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch (Exception) { } return null; }
            return p.ExitCode switch { 0 => true, 1 => false, _ => null };
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return null; }
    }
}
