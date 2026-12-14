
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

/// <summary>The one timeout and retry policy for git (WOR-0490, DAR-0002): <see cref="Run"/> runs it once and waits at
/// most <c>timeout</c>, <see cref="Read"/> runs a read once more when git never answered. It starts nothing itself: every
/// call goes through an <see cref="IGit"/>, the real <see cref="ProcessGit"/> by default (<see cref="GitRunner"/>'s
/// statics) or a fake a test hands in with <see cref="GitRunner.On"/>.</summary>
public sealed class GitClient(IGit git)
{
    public IGit Git => git;

    /// <summary>This client, or one over <paramref name="other"/> when a caller hands in its own git (a test's fake);
    /// what the optional <c>IGit? git = null</c> parameters of the static readers resolve through.</summary>
    public GitClient With(IGit? other) => other is null || other == git ? this : new GitClient(other);

    public GitResult Run(string dir, params string[] args) => RunWith(dir, GitRunner.DefaultTimeout, null, null, args);

    public GitResult Run(string dir, TimeSpan timeout, params string[] args) => RunWith(dir, timeout, null, null, args);

    public GitResult RunWithInput(string dir, TimeSpan timeout, string? input, params string[] args) => RunWith(dir, timeout, null, input, args);

    /// <summary>git <paramref name="args"/> in <paramref name="dir"/>, <paramref name="input"/> on its stdin when given,
    /// <paramref name="env"/> set for this call only (a token a credential helper reads, say).</summary>
    public GitResult RunWith(string dir, TimeSpan timeout, IReadOnlyDictionary<string, string>? env, string? input, params string[] args) =>
        Bytes(dir, timeout, env, input, args).ToResult();

    /// <summary>As <see cref="RunWith"/>, with standard output as the bytes git wrote (a blob).</summary>
    public GitOutput Bytes(string dir, TimeSpan timeout, IReadOnlyDictionary<string, string>? env, string? input, params string[] args)
    {
        GitRunner.Note(args);
        return git.Run(dir, args, timeout, env, input);
    }

    /// <summary>A git call that only reads (log, status, rev-parse…), run once more <see cref="GitRunner.ReadRetry"/> later
    /// when the first <see cref="GitResult.DidNotRun"/> (WOR-0383): a git held by Windows' "unable to start correctly" box
    /// answered nothing, so Home showed no commits and a status no branch. Never for a call that changes anything.</summary>
    /// <remarks>A start Windows refused for want of memory (<see cref="StartFailure"/>, WOR-0395: at 95% commit 13 of 250
    /// git starts at once were) is tried again after each of <see cref="StartFailure.Pauses"/> too, since a commit spike
    /// can outlast one second; a git that ran past its time is tried once, as before.</remarks>
    public GitResult Read(string dir, TimeSpan timeout, params string[] args)
    {
        var r = Run(dir, timeout, args);
        if (!r.DidNotRun) return r;
        if (r.TimedOut)
        {
            Thread.Sleep(GitRunner.ReadRetry);
            return Run(dir, timeout, args);
        }
        foreach (var pause in StartFailure.Pauses)
        {
            Thread.Sleep(pause);
            r = Run(dir, timeout, args);
            if (!r.DidNotRun) break;
        }
        return r;
    }
}

/// <summary>The real git through <see cref="GitClient"/>, as the statics every feature calls (DAR-0002): what Repo (its
/// reads and its push) and LiveCopy each had a copy of. A feature a test must fake takes an <see cref="IGit"/> and asks
/// <see cref="GitClient.With"/>; nothing here is swapped by a test.</summary>
public static class GitRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long after a git that <see cref="GitResult.DidNotRun"/> a <see cref="GitClient.Read"/> runs it once more.</summary>
    public static readonly TimeSpan ReadRetry = TimeSpan.FromSeconds(1);

    static readonly GitClient Real = new(ProcessGit.Shared);

    /// <summary>The composition root's git (WOR-0525): the one place that names <see cref="ProcessGit"/>. A feature takes an
    /// <see cref="IGit"/> or a <see cref="GitClient"/> from here when it is made and keeps it. The old statics that ran
    /// git for any caller (<c>Run</c>, <c>Read</c>, <c>On</c>) are gone (WOR-0534): call them on this client.</summary>
    public static GitClient Default => Real;
    /// <summary>For the tests (WOR-0325): while set, every git started on this thread through a <see cref="GitClient"/>
    /// adds its arguments, so a test can count what a call starts.</summary>
    [ThreadStatic] internal static List<string[]>? Started;

    internal static void Note(IEnumerable<string> args) => Started?.Add([.. args]);

    /// <summary>For the tests (WOR-0371): while set, every git process <see cref="ProcessGit"/> starts on this thread adds
    /// its id and start time, so a test can see whether one is still running.</summary>
    [ThreadStatic] internal static List<(int Pid, DateTime Start, string[] Args)>? Processes;
}