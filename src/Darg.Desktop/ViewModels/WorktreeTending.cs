using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Keeps a project's agent worktrees from piling up (WOR-0275, <see cref="AgentWorktrees"/>): a card's go once its
/// last agent is forgotten (<see cref="CardDone"/>, tried again while something still holds one), the rest are swept
/// <see cref="FirstSweep"/> after the project opens and every <see cref="Every"/>, and the folder's size is measured after
/// each, warned about past the instance's <see cref="InstanceConfig.WorktreeWarnGb"/>. Worktrees kept with work in them are
/// listed (<see cref="Kept"/>), which Setup shows. The git and the disk walk run off the UI thread, one job at a time.</summary>
public sealed partial class WorktreeTending : ObservableObject, IDisposable
{
    readonly Func<IReadOnlyList<string>> _repos;
    readonly Func<IReadOnlySet<string>> _busy;
    readonly SemaphoreSlim _one = new(1, 1);
    IUiTimer? _timer;
    readonly TimeProvider _clock;
    readonly IUiTimers _timers;
    DateTimeOffset _measured = DateTimeOffset.MinValue;
    bool _stopped;

    public static readonly TimeSpan FirstSweep = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    /// <summary>How long after an agent is forgotten its card's worktrees are looked at: its process is still ending.</summary>
    public static readonly TimeSpan AfterForget = TimeSpan.FromSeconds(3);
    /// <summary>A worktree still held after a forget is tried again this long after, <see cref="Tries"/> times in all.</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(20);
    public const int Tries = 3;
    /// <summary>The size is measured again after a card's clean-up only when the last measure is older than this.</summary>
    public static readonly TimeSpan MeasureEvery = TimeSpan.FromMinutes(5);

    /// <param name="repos">The project's repos here.</param>
    /// <param name="busy">The cards an agent here is still on (read on the UI thread).</param>
    public WorktreeTending(Func<IReadOnlyList<string>> repos, Func<IReadOnlySet<string>> busy, TimeProvider? clock = null, IUiTimers? timers = null)
    {
        _clock = clock ?? TimeProvider.System;
        _timers = timers ?? UiTimers.Real;
        _repos = repos;
        _busy = busy;
    }

    /// <summary>The warning's size in GB (the instance's setting); 0: never.</summary>
    public Func<double> WarnGb { get; set; } = () => AgentWorktrees.DefaultWarnGb;

    /// <summary>The worktrees folders' size, summed over the project's repos, once measured.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeText))] public partial WorktreeSize? Size { get; set; }

    /// <summary>The warning (past <see cref="WarnGb"/>), or null.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWarning))] public partial string? Warning { get; set; }
    public bool HasWarning => Warning is not null;

    /// <summary>What the last clean-up did, for Setup.</summary>
    [ObservableProperty] public partial string Note { get; set; } = "";

    /// <summary>A clean-up or measure is under way.</summary>
    [ObservableProperty] public partial bool Working { get; set; }

    /// <summary>Worktrees left in place and why; one holding work (<see cref="KeptWorktree.HoldsWork"/>) is flagged.</summary>
    public ObservableCollection<KeptWorktree> Kept { get; } = [];

    /// <summary>How many kept worktrees hold work only they have.</summary>
    public int KeptWithWork => Kept.Count(k => k.HoldsWork);

    public string SizeText => Size is { } s
        ? $"{AgentWorktrees.Bytes(s.Bytes)} in {s.Folders} {(s.Folders == 1 ? "folder" : "folders")} under {AgentWorktrees.Folder}"
        : "Not measured yet.";

    /// <summary>Raised on the UI thread when the size, the warning or the kept list changed.</summary>
    public event Action? Changed;

    /// <summary>Start the periodic sweep.</summary>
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

    /// <summary>The project is going: its sweep timer stops and the one-job-at-a-time gate is let go.</summary>
    public void Dispose()
    {
        Stop();
        _one.Dispose();
    }

    /// <summary>Clean up now (Setup's button): the same sweep, then a fresh measure.</summary>
    [RelayCommand]
    Task CleanNow() => SweepNow();

    /// <summary>Sweep every repo's worktrees folder, then measure it.</summary>
    /// <param name="idle">How long git must have seen nothing done in a worktree (<see cref="AgentWorktrees.Idle"/>).</param>
    public Task SweepNow(TimeSpan? idle = null, TimeSpan? leftoverAge = null)
    {
        var repos = _repos();
        return Run(() =>
        {
            return repos.Select(r => AgentWorktrees.Sweep(r, LiveBusy, idle, leftoverAge)).ToList();
        }, results =>
        {
            ListSync(Kept, results.SelectMany(r => r.Kept).ToList());
            var removed = results.Sum(r => r.Removed.Count);
            var deleted = results.Sum(r => r.LeftoversDeleted.Count);
            var held = results.Sum(r => r.LeftoversHeld.Count);
            Note = $"Last clean-up {_clock.GetLocalNow():HH:mm}: {Count(removed, "worktree")} removed, {Count(deleted, "leftover folder")} deleted" +
                   (held > 0 ? $", {held} still held by a program (tried again later)" : "") + ".";
        }, measure: true);
    }

    /// <summary>A card's last agent here was forgotten: its worktrees go, unless one holds work or something still uses
    /// it, in which case it is tried again a few times while that program ends.</summary>
    public void CardDone(string card) => _ = CardDoneAsync(card);

    async Task CardDoneAsync(string card)
    {
        for (var attempt = 0; attempt < Tries && !_stopped; attempt++)
        {
            await Task.Delay(attempt == 0 ? AfterForget : Retry, _clock);
            if (_stopped || _busy().Contains(card)) return; // another agent took the card up meanwhile
            var repos = _repos();
            var held = false;
            await Run(() =>
            {
                return repos.Select(r => AgentWorktrees.ForCard(r, card, LiveBusy)).ToList();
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

    /// <summary>Whether an agent is on the card, read now (WOR-0439): a sweep waits its turn behind another job and then
    /// walks a repo's worktrees for minutes, so a list of busy cards taken when it was asked for is stale by the time it
    /// reaches a worktree. Called from the pool, it reads the agents on the UI thread.</summary>
    bool LiveBusy(string card) =>
        Dispatcher.UIThread.CheckAccess() ? _busy().Contains(card) : Dispatcher.UIThread.Invoke(() => _busy().Contains(card));

    /// <summary>Measure the folder now (as the project opens, so Setup and the footer have it).</summary>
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
                    var sizes = repos.Select(AgentWorktrees.Measure).ToList();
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
