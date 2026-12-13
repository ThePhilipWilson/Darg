using System.Diagnostics;
using System.Text;

namespace Darg.Core.Git;

/// <summary>What a git call gave back: its exit code (-1 when git wasn't there or ran past its time), what it wrote to
/// standard output, what it wrote to standard error (or why it never ran), and whether it was ended for running past
/// its time.</summary>
public sealed record GitResult(int Code, string Output, string Error, bool TimedOut = false)
{
    public bool Ok => Code == 0;

    /// <summary>Output and error together, as a person reads a failure.</summary>
    public string Text => (Output + Error).Trim();

    /// <summary>Git never answered (WOR-0383): it ran past its time, or ended with an exit code outside git's own (0 to 255)
    /// having said nothing. On a machine short of memory Windows fails to start git (0xC0000142, its DLLs failing to load)
    /// and shows "The application was unable to start correctly" as a hard-error box, which no error mode suppresses and
    /// which holds the process until it is killed at its time limit; or the process just dies with that code.</summary>
    /// Git for Windows' launcher failing to start the real git for want of memory (exit 1, "error launching git: The
    /// paging file is too small…") counts too: <see cref="StartFailure"/> (WOR-0395).
    public bool DidNotRun => TimedOut || StartFailure.Is(Code, Output, Error);
}

/// <summary>Runs git once and waits, at most <c>timeout</c> (DAR-0002): what Repo (its reads and its push) and LiveCopy
/// each had a copy of.
/// Paths come back unquoted (<c>core.quotepath=off</c>), both streams are read as they come so a big one can't block
/// the other, git never stops to ask for a password (<c>GIT_TERMINAL_PROMPT=0</c>), and a call past its time is killed
/// with what it started.</summary>
public static class GitRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    public static GitResult Run(string dir, params string[] args) => RunWithInput(dir, DefaultTimeout, null, args);

    public static GitResult Run(string dir, TimeSpan timeout, params string[] args) => RunWithInput(dir, timeout, null, args);

    /// <summary>git <paramref name="args"/> in <paramref name="dir"/>, with <paramref name="input"/> written to its stdin
    /// when given (closed at once otherwise, so a command that reads it never waits).</summary>
    public static GitResult RunWithInput(string dir, TimeSpan timeout, string? input, params string[] args) =>
        RunWith(dir, timeout, null, input, args);

    /// <summary>As <see cref="RunWithInput"/>, with <paramref name="env"/> set for this call only (a token a credential
    /// helper reads, say).</summary>
    /// <summary>For the tests (WOR-0325): while set, every git process started on this thread through here or
    /// <see cref="CardTravel"/> adds its arguments, so a test can count what a call starts.</summary>
    [ThreadStatic] internal static List<string[]>? Started;

    internal static void Note(IEnumerable<string> args) => Started?.Add([.. args]);

    /// <summary>For the tests (WOR-0371): while set, every git process started on this thread through
    /// <see cref="RunWith"/> adds its id and start time, so a test can see whether one is still running.</summary>
    [ThreadStatic] internal static List<(int Pid, DateTime Start, string[] Args)>? Processes;

    /// <summary>How long after a git that <see cref="GitResult.DidNotRun"/> a <see cref="Read"/> runs it once more.</summary>
    public static readonly TimeSpan ReadRetry = TimeSpan.FromSeconds(1);

    /// <summary>A git call that only reads (log, status, rev-parse…), run once more <see cref="ReadRetry"/> later when the
    /// first <see cref="GitResult.DidNotRun"/> (WOR-0383): a git held by Windows' "unable to start correctly" box answered
    /// nothing, so Home showed no commits and a status no branch. Never for a call that changes anything.</summary>
    /// <remarks>A start Windows refused for want of memory (<see cref="StartFailure"/>, WOR-0395: at 95% commit 13 of 250
    /// git starts at once were) is tried again after each of <see cref="StartFailure.Pauses"/> too, since a commit spike
    /// can outlast one second; a git that ran past its time is tried once, as before.</remarks>
    public static GitResult Read(string dir, TimeSpan timeout, params string[] args)
    {
        var r = Run(dir, Wait(timeout), args);
        if (!r.DidNotRun) return r;
        if (r.TimedOut)
        {
            Thread.Sleep(ReadRetry);
            return Run(dir, Wait(timeout), args);
        }
        foreach (var pause in StartFailure.Pauses)
        {
            Thread.Sleep(pause);
            r = Run(dir, Wait(timeout), args);
            if (!r.DidNotRun) break;
        }
        return r;
    }

    sealed record GitStandIn(string Path, TimeSpan? Wait);
    static readonly AsyncLocal<GitStandIn?> StandIn = new();

    /// <summary>For the tests: every git started through here in this async flow is <paramref name="path"/> instead (a fake
    /// that hangs or dies on cue), ended after <paramref name="wait"/> when given, until disposed. Tests beside it don't
    /// see it.</summary>
    public static IDisposable UseGit(string path, TimeSpan? wait = null)
    {
        var before = StandIn.Value;
        StandIn.Value = new GitStandIn(path, wait);
        return new PutBack(() => StandIn.Value = before);
    }

    sealed class PutBack(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    static TimeSpan Wait(TimeSpan timeout) => StandIn.Value?.Wait ?? timeout;

    public static GitResult RunWith(string dir, TimeSpan timeout, IReadOnlyDictionary<string, string>? env, string? input, params string[] args)
    {
        Note(args);
        var psi = new ProcessStartInfo(StandIn.Value?.Path ?? "git")
        {
            WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi)!;
            Processes?.Add((p.Id, p.StartTime, args));
            var (output, error) = Pipes.ReadBoth(p, "git"); // WOR-0331: on threads of their own, not the pool's
            try
            {
                if (input is not null) p.StandardInput.Write(input);
                p.StandardInput.Close();
            }
            catch (IOException) { } // git ended without reading it; its exit code says why
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return new GitResult(-1, "", $"git {string.Join(' ', args)} took over {Describe(timeout)}", TimedOut: true);
            }
            p.WaitForExit(); // the streams' last lines
            return new GitResult(p.ExitCode, output.Result, error.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new GitResult(-1, "", e.Message); // no git on PATH, or a folder that isn't there
        }
    }

    static string Describe(TimeSpan t) =>
        t.TotalSeconds < 120 ? $"{t.TotalSeconds:0} seconds" : $"{t.TotalMinutes:0} minutes";
}
