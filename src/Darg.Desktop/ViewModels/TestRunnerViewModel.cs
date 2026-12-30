using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class TestItemRow : ObservableObject
{
    readonly TestItem? _live;
    readonly TestItemRecord? _record;

    public TestItemRow(TestItem live) => _live = live;
    public TestItemRow(TestItemRecord record) => _record = record;

    public TestItem? Live => _live;
    public string Name => _live?.Name ?? _record!.Name;
    public string Command => _live?.Command ?? _record!.Command;
    public string Status => _live?.Status.ToString() ?? _record!.Status;
    public int Passed => _live?.Passed ?? _record!.Passed;
    public int Failed => _live?.Failed ?? _record!.Failed;
    public int Skipped => _live?.Skipped ?? _record!.Skipped;
    public IReadOnlyList<string> Log => _live?.Log ?? _record!.Log;
    public IReadOnlyList<string> FailedNames => _live?.FailedNames ?? _record!.FailedNames;
    public double Percent => (_live?.Fraction ?? (Status is nameof(TestStatus.Pending) ? 0 : 1)) * 100;
    public bool IsRunning => Status == nameof(TestStatus.Running);
    public bool CanSkip => _live is { IsFinished: false };
    public string Counts => $"{Passed} passed · {Failed} failed" + (Skipped > 0 ? $" · {Skipped} skipped" : "");
    public string Line => $"{Name}: {Status.ToLowerInvariant()}, {Counts}";

    public void Refresh() => OnPropertyChanged(string.Empty);
}

public sealed partial class TestRunRow : ObservableObject
{
    readonly Dictionary<TestItem, TestItemRow> _rows = [];
    readonly TestRunRecord? _record;

    public TestRunRow(TestRun run) { Run = run; Refresh(); }
    public TestRunRow(TestRunRecord record)
    {
        _record = record;
        foreach (var i in record.Items) Items.Add(new TestItemRow(i));
    }

    public TestRun? Run { get; }
    public TestRunRecord? Record => _record;
    public ObservableCollection<TestItemRow> Items { get; } = [];

    public string Id => Run?.Id ?? _record!.Id;
    public string Origin => Run?.Origin ?? _record!.Origin;
    public string Reason => Run?.Reason ?? _record!.Reason;
    public string State => Run?.State.ToString() ?? _record!.State;
    public bool IsActive => Run is { IsActive: true };
    public bool CanPause => Run is { State: TestRunState.Running };
    public bool CanResume => Run is { State: TestRunState.Paused };
    public bool IsLive => Run is not null;
    public bool HasFailures => Failed > 0 || Items.Any(i => i.Status == nameof(TestStatus.Failed));
    public int Passed => Run?.Passed ?? _record!.Passed;
    public int Failed => Run?.Failed ?? _record!.Failed;
    public double Percent => Run is { } r ? r.Fraction * 100 : 100;
    public string Title => $"{Id} · {Origin}";
    public string Counts => $"{Passed} passed · {Failed} failed";
    public string StateLine => Run is { } r
        ? $"{State} · {r.FinishedItems}/{r.Items.Count} targets" + (r.Attempt > 1 ? $" · attempt {r.Attempt}" : "") + (r.IsPaused ? " · holds before the next target" : "")
        : $"{State} · {_record!.Ended.ToLocalTime():yyyy-MM-dd HH:mm}";
    public string Meta => $"{Origin}: {Reason}";

    public void Refresh()
    {
        if (Run is { } run)
        {
            var now = run.Items.Select(i =>
            {
                if (!_rows.TryGetValue(i, out var row)) _rows[i] = row = new TestItemRow(i);
                return row;
            }).ToList();
            foreach (var gone in _rows.Keys.Where(k => !run.Items.Contains(k)).ToList()) _rows.Remove(gone);
            TestRunnerViewModel.Sync(Items, now);
            foreach (var r in now) r.Refresh();
        }
        OnPropertyChanged(string.Empty);
    }
}

public sealed partial class TestRunnerViewModel : ObservableObject, IDisposable
{
    public static readonly string[] Filters = ["All", "Running", "Failed", "Passed", "Skipped", "Pending"];

    readonly IUiThread _ui;
    readonly Dictionary<TestRun, TestRunRow> _rows = [];
    int _pending;
    bool _disposed;

    public TestRunnerViewModel(string project, string folder, IProcessStarter processes, IFileStore files, TimeProvider clock, string instanceFolder, IUiThread? ui = null)
    {
        _ui = ui ?? UiThreads.Real;
        Project = project;
        Folder = folder;
        var history = new TestRunHistory(files, Path.Combine(instanceFolder, "test-runs", project + ".json"));
        Runner = new TestRunner(processes, clock, history);
        Runner.Changed += OnChanged;
        Runner.Recorded += _ => { OnChanged(null); ReloadHistory(); };
    }

    public string Project { get; }
    public string Folder { get; }
    public TestRunner Runner { get; }
    public ObservableCollection<TestRunRow> Runs { get; } = [];
    public ObservableCollection<TestRunRow> History { get; } = [];
    public ObservableCollection<TestItemRow> ShownItems { get; } = [];

    [ObservableProperty] public partial string Commands { get; set; } = "dotnet test";
    [ObservableProperty] public partial string Reason { get; set; } = "";
    [ObservableProperty] public partial string StatusFilter { get; set; } = "All";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string LogText { get; set; } = "";
    [ObservableProperty] public partial TestRunRow? SelectedRun { get; set; }
    [ObservableProperty] public partial TestRunRow? SelectedPast { get; set; }
    [ObservableProperty] public partial TestRunRow? Shown { get; set; }
    [ObservableProperty] public partial TestItemRow? SelectedItem { get; set; }
    public bool HasRuns => Runs.Count > 0;
    public bool HasHistory => History.Count > 0;
    public bool HasShown => Shown is not null;
    public bool ShownIsLive => Shown?.IsLive == true;
    public bool CanRerunFailed => Shown is { IsActive: false, HasFailures: true };

    partial void OnSelectedRunChanged(TestRunRow? value) { if (value is not null) SelectedPast = null; Shown = value ?? SelectedPast; }
    partial void OnSelectedPastChanged(TestRunRow? value) { if (value is not null) SelectedRun = null; Shown = SelectedRun ?? value; }
    partial void OnShownChanged(TestRunRow? value)
    {
        SelectedItem = null;
        OnPropertyChanged(nameof(HasShown));
        OnPropertyChanged(nameof(ShownIsLive));
        RefreshShown();
    }
    partial void OnStatusFilterChanged(string value) => RefreshShown();
    partial void OnSelectedItemChanged(TestItemRow? value) => RefreshLog();

    public static void Sync<T>(ObservableCollection<T> list, IReadOnlyList<T> now) where T : class
    {
        foreach (var gone in list.Where(x => !now.Contains(x)).ToList()) list.Remove(gone);
        for (var i = 0; i < now.Count; i++)
        {
            if (i < list.Count && ReferenceEquals(list[i], now[i])) continue;
            var at = list.IndexOf(now[i]);
            if (at >= 0) list.Move(at, i); else list.Insert(i, now[i]);
        }
    }

    public static IReadOnlyList<TestTarget> Parse(string commands) =>
    [
        .. commands.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0)
            .Select((l, i) =>
            {
                var arrow = l.IndexOf("=>", StringComparison.Ordinal);
                return arrow > 0 ? new TestTarget(l[..arrow].Trim(), l[(arrow + 2)..].Trim())
                    : new TestTarget(l.Length > 40 ? l[..40] + "…" : l, l);
            }),
    ];

    public TestRun Start(string origin, string reason, IReadOnlyList<TestTarget> targets)
    {
        var run = Runner.Start(new TestRunRequest(Project, origin, reason, targets, Folder));
        Track(run);
        return run;
    }

    [RelayCommand]
    void StartFromBox()
    {
        try
        {
            var run = Start("Test runner page", Reason.Trim().Length > 0 ? Reason.Trim() : "started by hand", Parse(Commands));
            Status = $"Started {run.Id}.";
            SelectedRun = _rows[run];
        }
        catch (InvalidOperationException e) { Status = e.Message; }
    }

    TestRunRow Track(TestRun run)
    {
        if (_rows.TryGetValue(run, out var row)) return row;
        row = new TestRunRow(run);
        _rows[run] = row;
        Runs.Insert(0, row);
        OnPropertyChanged(nameof(HasRuns));
        return row;
    }

    [RelayCommand] void Pause(TestRunRow row) { if (row.Run is { } r) Status = Runner.Pause(r) ? $"{r.Id} paused: the target running finishes, then it waits." : $"{r.Id} isn't running."; }
    [RelayCommand] void Resume(TestRunRow row) { if (row.Run is { } r) Status = Runner.Resume(r) ? $"{r.Id} resumed." : $"{r.Id} isn't paused."; }
    [RelayCommand] void Restart(TestRunRow row) { if (row.Run is { } r && Runner.Restart(r)) Status = $"{r.Id} started over (attempt {r.Attempt})."; }
    [RelayCommand] void Cancel(TestRunRow row) { if (row.Run is { } r) Status = Runner.Cancel(r) ? $"{r.Id} cancelled." : $"{r.Id} has already finished."; }

    [RelayCommand]
    void Skip(TestItemRow item)
    {
        if (Shown?.Run is { } r && item.Live is { } i) Status = Runner.Skip(r, i) ? $"Skipped {i.Name}." : $"{i.Name} has already finished.";
    }

    [RelayCommand]
    void RerunFailed(TestRunRow row)
    {
        try
        {
            var run = row.Run is { } live ? Runner.RerunFailed(live) : Runner.RerunFailed(row.Record!);
            SelectedRun = Track(run);
            Status = $"Started {run.Id}, the failed targets of {row.Id}.";
        }
        catch (InvalidOperationException e) { Status = e.Message; }
    }

    void OnChanged(TestRun? run)
    {
        if (_disposed || Interlocked.Exchange(ref _pending, 1) == 1) return;
        _ui.Post(() =>
        {
            Interlocked.Exchange(ref _pending, 0);
            if (!_disposed) Refresh();
        });
    }

    public void Refresh()
    {
        foreach (var run in Runner.Runs) Track(run);
        foreach (var row in Runs) row.Refresh();
        RefreshShown();
    }

    public void Show()
    {
        Refresh();
        ReloadHistory();
    }

    void ReloadHistory()
    {
        if (_disposed) return;
        _ = Task.Run(() =>
        {
            var past = Runner.Past;
            _ui.Post(() =>
            {
                if (_disposed) return;
                var live = Runner.Runs.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Sync(History, [.. past.Where(r => !live.Contains(r.Id)).Select(r => History.FirstOrDefault(h => h.Record == r) ?? new TestRunRow(r))]);
                OnPropertyChanged(nameof(HasHistory));
            });
        });
    }
    void RefreshShown()
    {
        Shown?.Refresh();
        var items = Shown?.Items.Where(Matches).ToList() ?? [];
        Sync(ShownItems, items);
        OnPropertyChanged(nameof(CanRerunFailed));
        RefreshLog();
    }

    bool Matches(TestItemRow item) => StatusFilter == "All" || string.Equals(item.Status, StatusFilter, StringComparison.OrdinalIgnoreCase);

    void RefreshLog()
    {
        var log = SelectedItem?.Log;
        LogText = log is null ? "" : string.Join('\n', log.Skip(Math.Max(0, log.Count - 500)));
    }

    public string Describe() => string.Join("\n", Runner.Runs.Select(r =>
        string.Create(CultureInfo.InvariantCulture, $"{r.Id} {r.State} ({r.Origin}: {r.Reason}) {r.Passed} passed, {r.Failed} failed, {r.FinishedItems}/{r.Items.Count} targets")));

    public void Dispose()
    {
        _disposed = true;
        Runner.Changed -= OnChanged;
        foreach (var run in Runner.Runs) Runner.Cancel(run);
    }
}
