using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class WorktreeTending : ObservableObject, IDisposable
{
    readonly Func<IReadOnlyList<string>> _repos;
    readonly Func<IReadOnlySet<string>> _busy;
    readonly SemaphoreSlim _one = new(1, 1);
    IUiTimer? _timer;
    readonly IFileStore _files;
    readonly TimeProvider _clock;
    readonly IUiThread _ui;
    readonly IUiTimers _timers;
    DateTimeOffset _measured = DateTimeOffset.MinValue;
    bool _stopped;

    public static readonly TimeSpan FirstSweep = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan AfterForget = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(20);
    public const int Tries = 3;
    public static readonly TimeSpan MeasureEvery = TimeSpan.FromMinutes(5);

    public WorktreeTending(IFileStore files, Func<IReadOnlyList<string>> repos, Func<IReadOnlySet<string>> busy, TimeProvider? clock = null, IUiTimers? timers = null, IUiThread? ui = null)
    {
        _files = files;
        _clock = clock ?? TimeProvider.System;
        _timers = timers ?? UiTimers.Real;
        _ui = ui ?? UiThreads.Real;
        _repos = repos;
        _busy = busy;
    }

    public Func<double> WarnGb { get; set; } = () => AgentWorktrees.DefaultWarnGb;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeText))] public partial WorktreeSize? Size { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWarning))] public partial string? Warning { get; set; }
    public bool HasWarning => Warning is not null;

    [ObservableProperty] public partial string Note { get; set; } = "";

    [ObservableProperty] public partial bool Working { get; set; }

    public ObservableCollection<KeptWorktree> Kept { get; } = [];

    public int KeptWithWork => Kept.Count(k => k.HoldsWork);

    public string SizeText => Size is { } s
        ? $"{AgentWorktrees.Bytes(s.Bytes)} in {s.Folders} {(s.Folders == 1 ? "folder" : "folders")} under {AgentWorktrees.Folder}"
        : "Not measured yet.";

    public event Action? Changed;

    public void Start()
    {
        if (_stopped || _timer is not null) return;
        _timer = _timers.Create(FirstSweep, () =>
        {
            _timer!.Interval = Every;
            _ = SweepNow();
        });
        _timer.Start();
    }

    public void Stop()
    {
        _stopped = true;
        _timer?.Stop();
        _timer = null;
    }

    public void Dispose()
    {
        Stop();
        _one.Dispose();
    }

    [RelayCommand]
    Task CleanNow() => SweepNow();

    public Func<IReadOnlyList<WorktreeWork>, Task>? Ask { get; set; }

    public async Task SweepNow(TimeSpan? idle = null, TimeSpan? leftoverAge = null)
    {
        var repos = _repos();
        List<WorktreeWork> asking = [];
        await Run(() =>
        {
            var swept = repos.Select(r => AgentWorktrees.Sweep(_files, r, LiveBusy, idle, leftoverAge, _clock)).ToList();
            if (Ask is not null)
                asking = swept.SelectMany(r => r.Kept).Where(k => k is { Idle: true, HoldsWork: true }).Select(k => WorktreeDecisions.Look(_files, k)).OfType<WorktreeWork>().ToList();
            return swept;
        }, results =>
        {
            ListSync(Kept, results.SelectMany(r => r.Kept).ToList());
            var removed = results.Sum(r => r.Removed.Count);
            var deleted = results.Sum(r => r.LeftoversDeleted.Count);
            var held = results.Sum(r => r.LeftoversHeld.Count);
            Note = $"Last clean-up {_clock.GetLocalNow():HH:mm}: {Count(removed, "worktree")} removed, {Count(deleted, "leftover folder")} deleted" +
                   (held > 0 ? $", {held} still held by a program (tried again later)" : "") + ".";
        }, measure: true);
        if (asking.Count > 0 && Ask is { } ask && !_stopped)
        {
            try { await ask(asking); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Note = $"Couldn't ask about kept worktrees: {e.Message}"; }
        }
    }

    public void CardDone(string card) => _ = CardDoneAsync(card);

    async Task CardDoneAsync(string card)
    {
        for (var attempt = 0; attempt < Tries && !_stopped; attempt++)
        {
            await Task.Delay(attempt == 0 ? AfterForget : Retry, _clock);
            if (_stopped || _busy().Contains(card)) return;
            var repos = _repos();
            var held = false;
            await Run(() =>
            {
                return repos.Select(r => AgentWorktrees.ForCard(_files, r, card, LiveBusy)).ToList();
            }, results =>
            {
                var kept = results.SelectMany(r => r.Kept).ToList();
                foreach (var k in Kept.Where(k => string.Equals(k.Card, card, StringComparison.OrdinalIgnoreCase)).ToList()) Kept.Remove(k);
                foreach (var k in kept) Kept.Add(k);
                held = kept.Any(k => k.InUse);
                var removed = results.Sum(r => r.Removed.Count);
                if (removed > 0 || kept.Count > 0)
                    Note = $"{card} {_clock.GetLocalNow():HH:mm}: {Count(removed, "worktree")} removed" +
                           (kept.Count > 0 ? "; kept " + string.Join("; ", kept.Select(k => k.Text)) : "") + ".";
            }, measure: _clock.GetUtcNow() - _measured > MeasureEvery);
            if (!held) return;
        }
    }

    bool LiveBusy(string card) =>
        _ui.CheckAccess() ? _busy().Contains(card) : _ui.Invoke(() => _busy().Contains(card));

    public Task MeasureNow() => Run(() => 0, _ => { }, measure: true);

    async Task Run<T>(Func<T> work, Action<T> landed, bool measure)
    {
        var repos = _repos();
        try { await _one.WaitAsync(); }
        catch (ObjectDisposedException) { return; }
        try
        {
            if (_stopped) return;
            Working = true;
            var (result, sizeTotal) = await Task.Run(() =>
            {
                var r = work();
                WorktreeSize? size = null;
                if (measure)
                {
                    var sizes = repos.Select(r => AgentWorktrees.Measure(_files, r)).ToList();
                    size = new(sizes.Sum(s => s.Bytes), sizes.Sum(s => s.Folders));
                }
                return (r, size);
            });
            if (_stopped) return;
            landed(result);
            if (sizeTotal is not null)
            {
                _measured = _clock.GetUtcNow();
                Size = sizeTotal;
            }
            if (Size is { } s) Warning = AgentWorktrees.Warning(s, WarnGb());
            OnPropertyChanged(nameof(KeptWithWork));
            Changed?.Invoke();
        }
        catch (Exception e)
        {
            Note = $"Couldn't clean up agent worktrees: {e.Message}";
        }
        finally
        {
            Working = false;
            try { _one.Release(); } catch (ObjectDisposedException) { }
        }
    }

    static void ListSync(ObservableCollection<KeptWorktree> list, IReadOnlyList<KeptWorktree> now)
    {
        list.Clear();
        foreach (var k in now) list.Add(k);
    }

    static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}
