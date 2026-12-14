using System.Diagnostics;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Runs sync rounds (<see cref="SyncRound"/>) without being asked (AUT-0004; the Auto-sync plan's "When it runs"):
/// for every target at open (staggered), for one switched to and for the one on screen when the window gets focus (neither
/// within <see cref="Timings.Gap"/> of its last round), for all every <see cref="Timings.Every"/>, and <see cref="Timings.Quiet"/>
/// after the last change a watcher sees in a target's folder (leaving out <c>.mine</c> copies and git's own files). One round
/// at a time per target; a trigger during a round queues one more. Takes any folder and branch (<see cref="Target"/>), so the
/// per-user settings repo can join later; MainViewModel registers each project's <c>.darg</c>. Its state lives on the UI
/// thread; the rounds run off it.</summary>
public sealed class AutoSync : IDisposable
{
    /// <summary>The intervals: <c>DARG_SYNC_SECONDS</c> (the timer, 300), <c>DARG_SYNC_GAP_MS</c> (how soon after a round a
    /// switch or focus starts another, 60 000) and <c>DARG_SYNC_QUIET_MS</c> (the wait after the last change, 30 000), so
    /// tests run them in moments. <see cref="Stagger"/> spaces the rounds at open.</summary>
    public sealed record Timings(TimeSpan Every, TimeSpan Gap, TimeSpan Quiet, TimeSpan Stagger)
    {
        public static Timings Default { get; } = new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(3));

        /// <summary>How long making a card waits for the pull before it (AUT-0005; the plan's "given at most 3 seconds").</summary>
        public TimeSpan CardWait { get; init; } = TimeSpan.FromSeconds(3);
        /// <summary>How long closing waits for the push (AUT-0005; the close Question's "up to 10 seconds").</summary>
        public TimeSpan CloseWait { get; init; } = TimeSpan.FromSeconds(10);

        public static Timings FromEnvironment() => new(
            Read("DARG_SYNC_SECONDS", 1000) ?? Default.Every,
            Read("DARG_SYNC_GAP_MS", 1) ?? Default.Gap,
            Read("DARG_SYNC_QUIET_MS", 1) ?? Default.Quiet,
            Default.Stagger)
        {
            // tests of "pulled first" lengthen it, so a machine busy with other suites can't make the round miss 3 s
            CardWait = Read("DARG_SYNC_CARD_MS", 1) ?? Default.CardWait,
            // and so do the tests of pushing on close, for the 10 s (WOR-0334's, WOR-0368)
            CloseWait = Read("DARG_SYNC_CLOSE_MS", 1) ?? Default.CloseWait,
        };

        static TimeSpan? Read(string name, double msPer) =>
            double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0
                ? TimeSpan.FromMilliseconds(v * msPer) : null;
    }

    /// <summary>Why a round was asked for. <see cref="Switch"/> and <see cref="Focus"/> give way to a round that ended within
    /// the gap (or one running); <see cref="Changes"/> runs only when the folder has something uncommitted, so the files a
    /// pull wrote don't start another round.</summary>
    public enum Trigger { Open, Switch, Focus, Timer, Changes, Asked, Card }

    /// <summary>One folder to sync: a key (a project's id), the folder (a worktree or repo of its own), its branch, the round
    /// itself (called off the UI thread: a project's is <see cref="DargSync.Round"/>, which reads where it pushes with git
    /// and gh; any other folder's can be <see cref="SyncRound.Run"/>; a note says why it pushes nowhere, else ""), and what to
    /// do on the UI thread first (save what's typed). A round given a bool is told whether it was asked for (closing, a
    /// settled conflict: <see cref="Trigger.Asked"/>), when it commits everything; else it may hold some back (WOR-0343's
    /// conversation copies).</summary>
    public sealed class Target(string key, string folder, string branch, Func<bool, (SyncResult Result, string Note)> round, Action? before = null)
    {
        public Target(string key, string folder, string branch, Func<(SyncResult Result, string Note)> round, Action? before = null)
            : this(key, folder, branch, _ => round(), before) { }

        public string Key { get; } = key;
        public string Folder { get; } = folder;
        public string Branch { get; } = branch;
        internal Func<bool, (SyncResult Result, string Note)> Sync { get; } = round;
        internal Action? Before { get; } = before;

        /// <summary>How long after the last change this target's round runs, when sooner than <see cref="Timings.Quiet"/>
        /// (the settings repo's "a few seconds", PER-0009); null: the timings'.</summary>
        public TimeSpan? QuietFor { get; init; }

        /// <summary>Its round at open is its own (the settings repo's <see cref="PullNow"/>, or none when it isn't connected), so
        /// <see cref="Open"/> leaves it and it takes none of the projects' <see cref="Timings.Stagger"/> slots.</summary>
        public bool OpensItself { get; init; }

        /// <summary>The last round's end state, null before one has ended.</summary>
        public SyncState? State { get; internal set; }
        /// <summary>When the last round ended (MinValue: none yet).</summary>
        public DateTimeOffset LastEnded { get; internal set; } = DateTimeOffset.MinValue;
        /// <summary>Rounds run (not those skipped for want of changes or a branch).</summary>
        public int Rounds { get; internal set; }
        public bool Running { get; internal set; }
        /// <summary>The round running is a change round (<see cref="Trigger.Changes"/>), which ends without fetching when the
        /// folder has nothing uncommitted (WOR-0368): a focus, switch or card made meanwhile can't count on it to pull, so it
        /// queues one more round rather than giving way to it.</summary>
        internal bool MaySkip;
        /// <summary>A round is under way, as the footer says "syncing…": set once it has got past the check for changes (a
        /// change trigger with nothing uncommitted never shows), cleared as it ends.</summary>
        public bool Syncing { get; internal set; }
        internal bool Again;
        internal bool AgainOnlyIfChanged = true;
        /// <summary>The round queued after this one was asked for (<see cref="Trigger.Asked"/>), so it commits everything.</summary>
        internal bool AgainWhole;
        internal FileSystemWatcher? Watcher;
        internal IUiTimer? Quiet;
        internal IUiTimer? Opening;
        internal bool Gone;
        /// <summary>Rounds started, counting skipped ones: a waiter waits for the end of the round with its number.</summary>
        internal long Started;
        internal readonly List<(long Round, TaskCompletionSource Done)> Waiting = [];

        /// <summary>A task that ends when round <paramref name="round"/> (or a later one) has ended.</summary>
        internal Task EndOf(long round)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Waiting.Add((round, done));
            return done.Task;
        }

        /// <summary>A round ended: its waiters (every one, when the target goes) are let go.</summary>
        internal void Ended(bool all = false)
        {
            foreach (var w in Waiting.Where(w => all || w.Round <= Started).ToList()) { Waiting.Remove(w); w.Done.TrySetResult(); }
        }
    }

    readonly Dictionary<string, Target> _targets = new(StringComparer.OrdinalIgnoreCase);
    readonly IUiTimer _timer;
    readonly IUiTimers _timers;
    readonly TimeProvider _clock;
    bool _disposed;

    public Timings Times { get; }

    /// <summary>Whether a folder has anything uncommitted, asked off the UI thread by a change round before it syncs and by
    /// closing (folder, whether conversation copies count): git's status. A test replaces it to hold a change round at that
    /// check (WOR-0368).</summary>
    public Func<string, bool, bool> ChangesIn { get; init; } = (folder, conversations) => HasChanges(folder, conversations);

    /// <summary>A round ended (on the UI thread): its target and how it went. The footer's sync line hangs on this.</summary>
    public event Action<Target, SyncResult>? Ended;

    /// <summary>A round got under way (on the UI thread; <see cref="Target.Syncing"/> is set): the footer says "syncing…".
    /// Every one is followed by <see cref="Stopped"/>.</summary>
    public event Action<Target>? Started;

    /// <summary>A round that <see cref="Started"/> is over, however it ended (after <see cref="Ended"/> when it had a result).</summary>
    public event Action<Target>? Stopped;

    public AutoSync(Timings? times = null, TimeProvider? clock = null, IUiTimers? timers = null)
    {
        Times = times ?? Timings.FromEnvironment();
        _clock = clock ?? TimeProvider.System;
        _timers = timers ?? UiTimers.Real;
        _timer = _timers.Create(Times.Every, () => { foreach (var t in _targets.Values.ToList()) Run(t, Trigger.Timer); });
        _timer.Start();
    }

    public Target? this[string key] => _targets.GetValueOrDefault(key);
    public IReadOnlyCollection<Target> Targets => _targets.Values;

    /// <summary>Sync <paramref name="target"/> from now on, replacing any target with its key. Its folder is watched once it
    /// exists as a worktree of its own (looked for again on every timer round).</summary>
    public void Add(Target target)
    {
        if (_disposed) return;
        Remove(target.Key);
        _targets[target.Key] = target;
        Watch(target);
    }

    public void Remove(string key)
    {
        if (!_targets.Remove(key, out var t)) return;
        t.Gone = true;
        t.Ended(all: true);
        Unwatch(t);
        t.Opening?.Stop();
    }

    /// <summary>The app opened: a round for every target, a <see cref="Timings.Stagger"/> apart so they don't all start at once.</summary>
    public void Open()
    {
        var i = 0;
        foreach (var t in _targets.Values.Where(t => !t.OpensItself).ToList())
        {
            var delay = Times.Stagger * i++;
            if (delay <= TimeSpan.Zero) { Run(t, Trigger.Open); continue; }
            t.Opening = Once(delay, () => Run(t, Trigger.Open));
        }
    }

    /// <summary>A trigger for one target (by key); nothing for a key not registered.</summary>
    public void Poke(string? key, Trigger why)
    {
        if (key is not null && _targets.TryGetValue(key, out var t)) Run(t, why);
    }

    /// <summary>A round for <paramref name="key"/> now, waited on for up to <paramref name="wait"/>, blocking: the settings
    /// repo's pull as the app opens, before the last project is picked (PER-0009). Answers the round's result when it ended in
    /// time, else null (it carries on, and ends as any round does). The round itself never needs the UI thread, which this
    /// holds.</summary>
    public SyncResult? PullNow(string key, TimeSpan wait)
    {
        if (_disposed || !_targets.TryGetValue(key, out var t) || t.Gone) return null;
        if (Run(t, Trigger.Open) is not { } round) return null;
        try { return round.Wait(wait) ? round.Result : null; }
        catch (AggregateException) { return null; }
    }

    Task<SyncResult?>? Run(Target t, Trigger why)
    {
        if (_disposed || t.Gone) return null;
        // a round running gives way only if it will pull: a change round may end at its check for changes, having fetched
        // nothing (WOR-0368), so a trigger that wants a pull queues one more after it
        var pulling = t.Running && !t.MaySkip;
        if (why is Trigger.Switch or Trigger.Focus && (pulling || (!t.Running && _clock.GetLocalNow() - t.LastEnded < Times.Gap))) return null;
        if (why == Trigger.Open && pulling) return null; // a focus at start got there first
        if (t.Watcher is null) Watch(t); // the folder may have been put on its branch (or connected) since
        if (t.Running)
        {
            // one more after this one; it skips the commit-less check only if something other than a change asked for it
            t.AgainOnlyIfChanged = t.Again ? t.AgainOnlyIfChanged && why == Trigger.Changes : why == Trigger.Changes;
            t.AgainWhole = (t.Again && t.AgainWhole) || why == Trigger.Asked;
            t.Again = true;
            return null;
        }
        if (!ProjectData.IsSynced(t.Folder)) return null; // not on its own branch (yet): nothing to sync
        t.Running = true;
        t.Started++;
        try { t.Before?.Invoke(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { } // the round goes on; what was typed stays typed
        var onlyIfChanged = why == Trigger.Changes;
        t.MaySkip = onlyIfChanged;
        var whole = why == Trigger.Asked;
        var changesIn = ChangesIn;
        var round = Task.Run(() => Round(t, onlyIfChanged, whole, changesIn, () => Dispatcher.UIThread.Post(() => Began(t))));
        round.ContinueWith(done =>
            Dispatcher.UIThread.Post(() => Finished(t, done.IsCompletedSuccessfully ? done.Result : null)), TaskScheduler.Default);
        return round;
    }

    // ----- around making a card, and closing (AUT-0005) -----

    /// <summary>A card is about to be made in <paramref name="key"/>'s project: pull first, so the next id is worked out from
    /// the other machine's cards too (the project plan's answer on id clashes). Ends when the round running now, or one started
    /// for this, has ended, or after <see cref="Timings.CardWait"/> (the round carries on); a change round running, which
    /// may end without fetching, is followed by one more, and that is the one waited for (WOR-0368). Finished at once when there is
    /// nothing to pull: no such target, not on its own branch, or its last round found the remote unreachable.</summary>
    public Task BeforeCard(string? key)
    {
        if (_disposed || key is null || !_targets.TryGetValue(key, out var t) || t.Gone) return Task.CompletedTask;
        if (t.State?.Kind == SyncKind.Offline) return Task.CompletedTask;
        long wanted;
        if (!t.Running)
        {
            Run(t, Trigger.Card);
            if (!t.Running) return Task.CompletedTask; // not on its branch: nothing to pull
            wanted = t.Started;
        }
        else if (t.MaySkip)
        {
            Run(t, Trigger.Card); // queues a round that pulls, after the change round
            wanted = t.Started + 1;
        }
        else wanted = t.Started;
        var round = t.EndOf(wanted);
        return Task.WhenAny(round, Task.Delay(Times.CardWait, _clock));
    }

    /// <summary>A card was made: a round straight away, not after the quiet time (or one more after the round running now).</summary>
    public void AfterCard(string? key) => Poke(key, Trigger.Card);

    /// <summary>Whether closing should wait on a push: some target is on its own branch (a file check, so the window's Closing
    /// can decide at once).</summary>
    public bool MayPushOnClose() => !_disposed && _targets.Values.Any(t => !t.Gone && ProjectData.IsSynced(t.Folder));

    /// <summary>Closing, or ⟳ Restart or Update (AUT-0005, the close Question): a round now for every target with something to
    /// go (uncommitted changes, commits its last round couldn't push, or a round running), which commits at once and then
    /// pushes. Ends when they have, or after <see cref="Timings.CloseWait"/>, true when every one ended in time. How each went
    /// is its target's <see cref="Target.State"/>; one cut off keeps its commits, counted to push on the next open.</summary>
    public async Task<bool> PushBeforeClosing()
    {
        var by = Task.Delay(Times.CloseWait, _clock);
        var targets = _targets.Values.Where(t => !t.Gone && ProjectData.IsSynced(t.Folder))
            .Select(t => (Target: t, Busy: t.Running || (t.State?.Ahead ?? 0) > 0)).ToList();
        if (_disposed || targets.Count == 0) return true;
        var look = Task.Run(() => targets.Where(x => x.Busy || ChangesIn(x.Target.Folder, true)).Select(x => x.Target).ToList());
        if (await Task.WhenAny(look, by) != look) return false;
        var rounds = new List<Task>();
        foreach (var t in look.Result)
        {
            if (_disposed || t.Gone) continue;
            var round = t.Started + 1; // the one asked for here: run now, or after the one running
            Run(t, Trigger.Asked);
            if (t.Running) rounds.Add(t.EndOf(round));
        }
        var all = Task.WhenAll(rounds);
        return await Task.WhenAny(all, by) == all;
    }

    /// <summary>Off the UI thread: the round, or null when it was skipped (a change trigger and nothing uncommitted).</summary>
    SyncResult? Round(Target t, bool onlyIfChanged, bool whole, Func<string, bool, bool> changesIn, Action began)
    {
        if (onlyIfChanged && !changesIn(t.Folder, false)) return null;
        began();
        // WOR-0427: a round that threw (a git that couldn't start on a loaded machine, a file held) used to fault its task, and
        // Finished took a null result for a round skipped for want of changes: Rounds didn't count it, no state landed and
        // nothing said so. Try once more, then end with a state saying why.
        try
        {
            var (result, note) = RunOnce(t, whole);
            return WithNote(result, note);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new SyncResult(new SyncState(SyncKind.CantPush, _clock.GetLocalNow(), Reason: $"the round failed: {e.GetBaseException().Message}"), null, [], [], false);
        }
    }

    static (SyncResult Result, string Note) RunOnce(Target t, bool whole)
    {
        try { return t.Sync(whole); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Thread.Sleep(1000);
            return t.Sync(whole);
        }
    }

    /// <summary>A round's result with the note saying why it pushes nowhere as its reason, when it ended with no remote and
    /// no reason of its own (Sync now's rounds go through this too).</summary>
    public static SyncResult WithNote(SyncResult result, string note) =>
        result.State.Kind == SyncKind.NoRemote && note.Length > 0 && result.State.Reason.Length == 0
            ? result with { State = result.State with { Reason = note } }
            : result;

    void Began(Target t)
    {
        // posted before Finished, so it always lands first; a target gone meanwhile says nothing
        if (t.Gone || _disposed || !t.Running) return;
        t.Syncing = true;
        t.MaySkip = false; // past its check for changes: it fetches, so a trigger now can give way to it
        Started?.Invoke(t);
    }

    void Finished(Target t, SyncResult? result)
    {
        t.Running = false;
        t.MaySkip = false;
        var wasSyncing = t.Syncing;
        t.Syncing = false;
        t.Ended();
        if (result is not null)
        {
            t.LastEnded = _clock.GetLocalNow();
            t.Rounds++;
            t.State = result.State;
            if (!t.Gone && !_disposed) Ended?.Invoke(t, result);
        }
        if (wasSyncing && !t.Gone && !_disposed) Stopped?.Invoke(t);
        if (!t.Again) return;
        var onlyIfChanged = t.AgainOnlyIfChanged;
        var whole = t.AgainWhole;
        t.Again = false;
        t.AgainOnlyIfChanged = true;
        t.AgainWhole = false;
        Run(t, whole ? Trigger.Asked : onlyIfChanged ? Trigger.Changes : Trigger.Timer);
    }

    /// <summary>Anything in the folder not committed (a quick status, taking no lock git could trip over). Without
    /// <paramref name="conversations"/>, agents' conversation copies don't count (WOR-0343): a change round would only hold
    /// them back again, and the timer round commits them once they are still.</summary>
    public static bool HasChanges(string folder, bool conversations, string git = "git")
    {
        var psi = new ProcessStartInfo(git)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-c", "core.quotepath=off", "--no-optional-locks", "status", "--porcelain", "-z", "--untracked-files=all" }) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var (output, _) = Pipes.ReadBoth(p, "git"); // WOR-0331: on threads of their own, not the pool's
            if (!p.WaitForExit(TimeSpan.FromSeconds(30))) { try { p.Kill(true); } catch (InvalidOperationException) { } return true; }
            if (p.ExitCode != 0) return true; // unsure: let the round look
            // "XY path" entries, NUL-separated; a rename's second path (no XY) counts as a change, which is only cautious
            var entries = output.Result.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return conversations ? entries.Length > 0 : entries.Any(e => e.Length < 4 || !SyncRound.IsConversation(e[3..]));
        }
        // a git Windows couldn't start (WOR-0351: out of memory on a loaded machine) says nothing, which is "unsure", as a git
        // that exits with an error is: the round looks for itself. Answering false here made closing skip the push of a
        // change it hadn't looked at, so the window went with the card committed nowhere
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    // ----- the watcher -----

    void Watch(Target t)
    {
        if (t.Watcher is not null || !Directory.Exists(t.Folder) || !ProjectData.IsSynced(t.Folder)) return;
        try
        {
            var w = new FileSystemWatcher(t.Folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            void Poke(string path)
            {
                if (!Counts(t.Folder, path)) return;
                StallWatch.Shared.Count("Watch.Sync");
                Dispatcher.UIThread.Post(() => Changed(t));
            }
            w.Changed += (_, e) => Poke(e.FullPath);
            w.Created += (_, e) => Poke(e.FullPath);
            w.Deleted += (_, e) => Poke(e.FullPath);
            w.Renamed += (_, e) => { Poke(e.FullPath); Poke(e.OldFullPath); };
            w.Error += (_, _) => Dispatcher.UIThread.Post(() => Changed(t)); // events were lost: look anyway
            w.EnableRaisingEvents = true;
            t.Watcher = w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
    }

    /// <summary>Whether a change at <paramref name="path"/> starts a change round: not a <c>.mine</c> copy a conflict left
    /// (AUT-0001), not git's own (<c>.git</c>, its lock and the sync lock), not an agent's conversation copy (WOR-0343).</summary>
    public static bool Counts(string folder, string path)
    {
        var rel = Path.GetRelativePath(folder, path).Replace('\\', '/');
        if (rel == "." || rel.StartsWith("../", StringComparison.Ordinal)) return false;
        var first = rel.Split('/')[0];
        if (first.Equals(".git", StringComparison.OrdinalIgnoreCase)) return false;
        var name = Path.GetFileName(rel);
        if (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
        // WOR-0343: an agent's conversation copy, written at every turn's end, waits for the timer round once still
        return !MineCopy.Is(rel) && !SyncRound.IsConversation(rel);
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool Inside(string path, string folder)
    {
        var rel = Path.GetRelativePath(Path.GetFullPath(folder), Path.GetFullPath(path));
        return rel == "." || !(rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel));
    }

    /// <summary>A timer that runs <paramref name="run"/> once, <paramref name="after"/> from now, and can be started again.</summary>
    IUiTimer Once(TimeSpan after, Action run)
    {
        IUiTimer? timer = null;
        timer = _timers.Create(after, () => { timer!.Stop(); run(); });
        timer.Start();
        return timer;
    }

    void Changed(Target t)
    {
        if (_disposed || t.Gone) return;
        var quiet = t.QuietFor is { } q && q < Times.Quiet ? q : Times.Quiet;
        t.Quiet ??= Once(quiet, () => Run(t, Trigger.Changes));
        t.Quiet.Stop();
        t.Quiet.Start();
    }

    static void Unwatch(Target t)
    {
        t.Quiet?.Stop();
        if (t.Watcher is { } w) { w.EnableRaisingEvents = false; w.Dispose(); }
        t.Watcher = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        foreach (var t in _targets.Values) { t.Gone = true; t.Ended(all: true); Unwatch(t); t.Opening?.Stop(); }
        _targets.Clear();
    }
}
