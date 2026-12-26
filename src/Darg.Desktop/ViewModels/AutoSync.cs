using System.Diagnostics;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed class AutoSync : IDisposable
{
    public sealed record Timings(TimeSpan Every, TimeSpan Gap, TimeSpan Quiet, TimeSpan Stagger)
    {
        public static Timings Default { get; } = new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(3));

        public TimeSpan CardWait { get; init; } = TimeSpan.FromSeconds(3);
        public TimeSpan CloseWait { get; init; } = TimeSpan.FromSeconds(10);

        public static Timings FromEnvironment(IEnvironment env) => new(
            Read(env, "DARG_SYNC_SECONDS", 1000) ?? Default.Every,
            Read(env, "DARG_SYNC_GAP_MS", 1) ?? Default.Gap,
            Read(env, "DARG_SYNC_QUIET_MS", 1) ?? Default.Quiet,
            Default.Stagger)
        {
            CardWait = Read(env, "DARG_SYNC_CARD_MS", 1) ?? Default.CardWait,
            CloseWait = Read(env, "DARG_SYNC_CLOSE_MS", 1) ?? Default.CloseWait,
        };

        static TimeSpan? Read(IEnvironment env, string name, double msPer) =>
            double.TryParse(env.Variable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0
                ? TimeSpan.FromMilliseconds(v * msPer) : null;
    }

    public enum Trigger { Open, Switch, Focus, Timer, Changes, Asked, Card }

    public sealed class Target(string key, string folder, string branch, Func<bool, (SyncResult Result, string Note)> round, Action? before = null)
    {
        public Target(string key, string folder, string branch, Func<(SyncResult Result, string Note)> round, Action? before = null)
            : this(key, folder, branch, _ => round(), before) { }

        public string Key { get; } = key;
        public string Folder { get; } = folder;
        public string Branch { get; } = branch;
        internal Func<bool, (SyncResult Result, string Note)> Sync { get; } = round;
        internal Action? Before { get; } = before;

        public TimeSpan? QuietFor { get; init; }

        public bool OpensItself { get; init; }

        public SyncState? State { get; internal set; }
        public DateTimeOffset LastEnded { get; internal set; } = DateTimeOffset.MinValue;
        public int Rounds { get; internal set; }
        public bool Running { get; internal set; }
        internal bool MaySkip;
        public bool Syncing { get; internal set; }
        internal bool Again;
        internal bool AgainOnlyIfChanged = true;
        internal bool AgainWhole;
        internal IFileWatcher? Watcher;
    internal void Unwatch()
    {
        Quiet?.Stop();
        Watcher?.Dispose();
        Watcher = null;
    }
        internal IUiTimer? Quiet;
        internal IUiTimer? Opening;
        internal bool Gone;
        internal long Started;
        internal readonly List<(long Round, TaskCompletionSource Done)> Waiting = [];

        internal Task EndOf(long round)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Waiting.Add((round, done));
            return done.Task;
        }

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

    public Func<string, bool, bool> ChangesIn { get; init; } = (folder, conversations) => HasChanges(folder, conversations, GitRunner.Default.Git);

    public event Action<Target, SyncResult>? Ended;

    public event Action<Target>? Started;

    public event Action<Target>? Stopped;

    readonly IFileWatch _files;
    readonly IUiThread _ui;
    readonly IFileStore _store;

    public AutoSync(Timings? times = null, TimeProvider? clock = null, IUiTimers? timers = null, IFileWatch? files = null, IUiThread? ui = null, IFileStore? store = null)
    {
        _ui = ui ?? UiThreads.Real;
        _store = store ?? Darg.Core.Platform.Adapters.DiskFileStore.Instance;
        _files = files ?? DiskFileWatch.Instance;
        Times = times ?? Timings.Default;
        _clock = clock ?? TimeProvider.System;
        _timers = timers ?? UiTimers.Real;
        _timer = _timers.Create(Times.Every, () => { foreach (var t in _targets.Values.ToList()) Run(t, Trigger.Timer); });
        _timer.Start();
    }

    public Target? this[string key] => _targets.GetValueOrDefault(key);
    public IReadOnlyCollection<Target> Targets => _targets.Values;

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

    public void Poke(string? key, Trigger why)
    {
        if (key is not null && _targets.TryGetValue(key, out var t)) Run(t, why);
    }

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
        var pulling = t.Running && !t.MaySkip;
        if (why is Trigger.Switch or Trigger.Focus && (pulling || (!t.Running && _clock.GetLocalNow() - t.LastEnded < Times.Gap))) return null;
        if (why == Trigger.Open && pulling) return null;
        if (t.Watcher is null) Watch(t);
        if (t.Running)
        {
            t.AgainOnlyIfChanged = t.Again ? t.AgainOnlyIfChanged && why == Trigger.Changes : why == Trigger.Changes;
            t.AgainWhole = (t.Again && t.AgainWhole) || why == Trigger.Asked;
            t.Again = true;
            return null;
        }
        if (!DiskProjectData.IsSynced(t.Folder)) return null;
        t.Running = true;
        t.Started++;
        try { t.Before?.Invoke(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        var onlyIfChanged = why == Trigger.Changes;
        t.MaySkip = onlyIfChanged;
        var whole = why == Trigger.Asked;
        var changesIn = ChangesIn;
        var round = Task.Run(() => Round(t, onlyIfChanged, whole, changesIn, () => _ui.Post(() => Began(t))));
        round.ContinueWith(done =>
            _ui.Post(() => Finished(t, done.IsCompletedSuccessfully ? done.Result : null)), TaskScheduler.Default);
        return round;
    }


    public Task BeforeCard(string? key)
    {
        if (_disposed || key is null || !_targets.TryGetValue(key, out var t) || t.Gone) return Task.CompletedTask;
        if (t.State?.Kind == SyncKind.Offline) return Task.CompletedTask;
        long wanted;
        if (!t.Running)
        {
            Run(t, Trigger.Card);
            if (!t.Running) return Task.CompletedTask;
            wanted = t.Started;
        }
        else if (t.MaySkip)
        {
            Run(t, Trigger.Card);
            wanted = t.Started + 1;
        }
        else wanted = t.Started;
        var round = t.EndOf(wanted);
        return Task.WhenAny(round, Task.Delay(Times.CardWait, _clock));
    }

    public void AfterCard(string? key) => Poke(key, Trigger.Card);

    public bool MayPushOnClose() => !_disposed && _targets.Values.Any(t => !t.Gone && DiskProjectData.IsSynced(t.Folder));

    public async Task<bool> PushBeforeClosing()
    {
        var by = Task.Delay(Times.CloseWait, _clock);
        var targets = _targets.Values.Where(t => !t.Gone && DiskProjectData.IsSynced(t.Folder))
            .Select(t => (Target: t, Busy: t.Running || (t.State?.Ahead ?? 0) > 0)).ToList();
        if (_disposed || targets.Count == 0) return true;
        var look = Task.Run(() => targets.Where(x => x.Busy || ChangesIn(x.Target.Folder, true)).Select(x => x.Target).ToList());
        if (await Task.WhenAny(look, by) != look) return false;
        var rounds = new List<Task>();
        foreach (var t in await look)
        {
            if (_disposed || t.Gone) continue;
            var round = t.Started + 1;
            Run(t, Trigger.Asked);
            if (t.Running) rounds.Add(t.EndOf(round));
        }
        var all = Task.WhenAll(rounds);
        return await Task.WhenAny(all, by) == all;
    }

    SyncResult? Round(Target t, bool onlyIfChanged, bool whole, Func<string, bool, bool> changesIn, Action began)
    {
        if (onlyIfChanged && !changesIn(t.Folder, false)) return null;
        began();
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

    public static SyncResult WithNote(SyncResult result, string note) =>
        result.State.Kind == SyncKind.NoRemote && note.Length > 0 && result.State.Reason.Length == 0
            ? result with { State = result.State with { Reason = note } }
            : result;

    void Began(Target t)
    {
        if (t.Gone || _disposed || !t.Running) return;
        t.Syncing = true;
        t.MaySkip = false;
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

    public static bool HasChanges(string folder, bool conversations, IGit git)
    {
        var r = GitRunner.Default.With(git).Run(folder, TimeSpan.FromSeconds(30), "--no-optional-locks", "status", "--porcelain", "-z", "--untracked-files=all");
        if (r.Code != 0) return true;
        var entries = r.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return conversations ? entries.Length > 0 : entries.Any(e => e.Length < 4 || !SyncRound.IsConversation(e[3..]));
    }

    void Watch(Target t)
    {
        if (t.Watcher is not null || !_store.DirectoryExists(t.Folder) || !DiskProjectData.IsSynced(t.Folder)) return;
        try
        {
            var w = _files.Watch(t.Folder, subfolders: true);
            void Poke(string path)
            {
                if (!Counts(t.Folder, path)) return;
                StallWatch.Shared.Count("Watch.Sync");
                _ui.Post(() => Changed(t));
            }
            w.Changed += e => { Poke(e.Path); if (e.OldPath is not null) Poke(e.OldPath); };
            w.Lost += () => _ui.Post(() => Changed(t));
            t.Watcher = w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
    }

    public static bool Counts(string folder, string path)
    {
        var rel = Path.GetRelativePath(folder, path).Replace('\\', '/');
        if (rel == "." || rel.StartsWith("../", StringComparison.Ordinal)) return false;
        var first = rel.Split('/')[0];
        if (first.Equals(".git", StringComparison.OrdinalIgnoreCase)) return false;
        var name = Path.GetFileName(rel);
        if (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
        return !MineCopy.Is(rel) && !SyncRound.IsConversation(rel);
    }

    public static bool Inside(string path, string folder)
    {
        var rel = Path.GetRelativePath(Path.GetFullPath(folder), Path.GetFullPath(path));
        return rel == "." || !(rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel));
    }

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

    static void Unwatch(Target t) => t.Unwatch();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        foreach (var t in _targets.Values) { t.Gone = true; t.Ended(all: true); Unwatch(t); t.Opening?.Stop(); }
        _targets.Clear();
    }
}
