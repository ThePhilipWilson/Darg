using System.Diagnostics;
using System.Globalization;

namespace Darg.Core.Platform;

/// <summary>How each run of Darg began and ended, a line each, in <c>exits.log</c> beside crash.log (WOR-0258).
///
/// On 2026-12-01 Darg went at 05:29 with agents running and was taken for a crash. It wasn't one: nothing in crash.log,
/// no .NET Runtime or Application Error event, no WER report; agents.log showed its spare session ended by "Darg is
/// closing", which only the main window's Closed runs, so the window had been asked to close and Darg shut down as
/// it should. Nothing said who asked. Now every close says what closed it (the title bar's ×, a close from outside
/// such as Alt+F4, the taskbar or another program's WM_CLOSE, Darg's own restart, Windows shutting down), whether Alt
/// was held and which program was in front; the process's end is logged too, a crash on a thread other than the UI's
/// goes to crash.log, and a run that logged neither (killed, the PC stopping) is named as the next one starts.</summary>
public static class ExitLog
{
    public const string FileName = "exits.log";

    /// <summary>Past this the log is cut to its newer half as Darg starts.</summary>
    public const long KeepBytes = 512 * 1024;

    public static string PathIn(string folder) => Path.Combine(folder, FileName);

    /// <summary>A line, stamped with the time and this process's id, so a run's lines can be told from another's.</summary>
    public static string Line(DateTime when, int pid, string what) =>
        $"{when.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} pid {pid} · {what}";

    /// <summary>Add a line for this process. Never throws: a log that can't be written mustn't stop a close.</summary>
    public static void Write(string folder, string what, IEnvironment env)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(PathIn(folder), Line(DateTime.Now, env.ProcessId, what) + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What closed the window, in words. <paramref name="reason"/> is Avalonia's WindowCloseReason by name;
    /// <paramref name="programmatic"/> its IsProgrammatic (true for a Close() call in Darg's own code, false for what
    /// Windows sends: Alt+F4, the taskbar's Close window, another program's WM_CLOSE).</summary>
    public static string Why(bool titleBarButton, string reason, bool programmatic, bool altDown = false, string? front = null)
    {
        var what = titleBarButton ? "the × in Darg's title bar"
            : reason switch
            {
                "OSShutdown" => "Windows signing out, restarting or shutting down",
                "ApplicationShutdown" => "Darg shutting itself down (the ⟳ menu's restart or update)",
                "OwnerWindowClosing" => "the window that owns it closing",
                _ when programmatic => "Darg's own code (a Close() call)",
                _ => "a close from outside Darg's code: Alt+F4, the taskbar's Close window, or another program sending it WM_CLOSE",
            };
        var also = new List<string>();
        if (altDown) also.Add("Alt was held");
        if (!string.IsNullOrWhiteSpace(front)) also.Add($"in front: {front}");
        return $"closing: {what} ({reason}{(programmatic ? ", programmatic" : "")}){(also.Count > 0 ? "; " + string.Join("; ", also) : "")}";
    }

    /// <summary>The start line: this process, what started it and where it runs from.</summary>
    public static string Started(string? parent, string exe) => $"started from {(string.IsNullOrWhiteSpace(parent) ? "an unknown process" : parent)}: {exe}";

    /// <summary>Runs before this one that began and never logged their end (no <c>ended</c> line for their pid after
    /// their <c>started</c>), leaving out any still running (<paramref name="running"/>, by pid); what's said about
    /// each depends on whether it got as far as closing. Read from the log's lines, oldest first.</summary>
    public static IReadOnlyList<string> Unfinished(IEnumerable<string> lines, Func<int, bool> running)
    {
        var open = new Dictionary<int, (string Started, string? Closing)>();
        foreach (var line in lines)
        {
            if (Parse(line) is not { } p) continue;
            if (p.What.StartsWith("started", StringComparison.Ordinal)) open[p.Pid] = (p.When, null);
            else if (p.What.StartsWith("ended", StringComparison.Ordinal) || p.What.StartsWith("crashed", StringComparison.Ordinal)) open.Remove(p.Pid);
            else if (p.What.StartsWith("closing", StringComparison.Ordinal) && open.TryGetValue(p.Pid, out var o)) open[p.Pid] = (o.Started, p.When);
        }
        return [.. open.Where(o => !running(o.Key)).Select(o => o.Value.Closing is { } closing
            ? $"the run of pid {o.Key} (started {o.Value.Started}) began closing at {closing} but never finished: it hung or was killed while closing"
            : $"the run of pid {o.Key} (started {o.Value.Started}) ended without closing or exiting: it was killed (Task Manager, a kill, its job), the PC stopped, or it crashed past crash.log (Windows' event log: Application Error or .NET Runtime; WER's ReportArchive)")];
    }

    static (string When, int Pid, string What)? Parse(string line)
    {
        // 2026-12-01 05:29:12.601 pid 1234 · what
        var at = line.IndexOf(" pid ", StringComparison.Ordinal);
        var dot = line.IndexOf(" · ", StringComparison.Ordinal);
        if (at < 0 || dot < at) return null;
        if (!int.TryParse(line.AsSpan(at + 5, dot - at - 5), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) return null;
        return (line[..at], pid, line[(dot + 3)..]);
    }

    /// <summary>As Darg starts: cut the log if it has grown past <see cref="KeepBytes"/>, name the runs before that never
    /// logged their end, then log this one's start with what started it.</summary>
    public static void Begin(string folder, string exe, IEnvironment env)
    {
        try
        {
            var path = PathIn(folder);
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                if (new FileInfo(path).Length > KeepBytes) File.WriteAllLines(path, lines[(lines.Length / 2)..]);
                foreach (var gone in Unfinished(lines, pid => IsDarg(pid, env))) Write(folder, "before this: " + gone, env);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Write(folder, Started(Parent(env), exe), env);
    }

    /// <summary>Whether a process of that id is a copy of Darg running now.</summary>
    static bool IsDarg(int pid, IEnvironment env)
    {
        if (pid == env.ProcessId) return true;
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName.StartsWith("Darg", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>This process's parent, by exe name and id ("explorer.exe 10380"), or null where it can't be read.</summary>
    static string? Parent(IEnvironment env)
    {
        var all = ChildProcesses.Snapshot();
        var me = all.FirstOrDefault(p => p.Id == env.ProcessId);
        if (me.Id == 0) return null;
        var parent = all.FirstOrDefault(p => p.Id == me.Parent);
        return parent.Id == 0 ? $"pid {me.Parent}, gone" : $"{parent.Name} {parent.Id}";
    }
}
