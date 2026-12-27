using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class ReportsViewModel : ObservableObject, IDisposable
{
    public string Folder { get; }
    readonly IFileWatcher? _watch;
    readonly IUiTimer _debounce;
    readonly TimeProvider _clock;

    public ObservableCollection<ReportRow> Reports { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelected))] public partial ReportRow? Selected { get; set; }
    public bool HasSelected => Selected is not null;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasUnread), nameof(UnreadText))] public partial int Unread { get; set; }
    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EmptyText))] public partial bool HasReports { get; set; }
    public string EmptyText => HasReports ? "Pick a report to read it."
        : "No reports yet. A card agent that is sure its work is done moves the card to done, writes a short report here (what was asked, what it did, its commits) and is forgotten; work that needs you to check it goes to the board's QA column with a short QA report here (marked to check), and its agent stays.";
    [ObservableProperty] public partial bool UnreadOnly { get; set; }
    public ObservableCollection<string> Kinds { get; } = [AllLabel, FinishedLabel, InvestigationLabel, QaLabel];
    const string AllLabel = "All reports", FinishedLabel = "Finished tasks", InvestigationLabel = "Investigations", QaLabel = "QA reports";
    [ObservableProperty] public partial int KindIndex { get; set; }
    partial void OnKindIndexChanged(int value) { if (value >= 0 && !_relabel) Apply(); }
    ReportKind? KindShown => KindIndex switch { 1 => ReportKind.Finished, 2 => ReportKind.Investigation, 3 => ReportKind.Qa, _ => null };
    [ObservableProperty] public partial string Status { get; set; } = "";

    public ObservableCollection<string> Stories { get; } = [AllStories];
    const string AllStories = "All stories";
    List<string> _storyNames = [];
    [ObservableProperty] public partial int StoryIndex { get; set; }
    partial void OnStoryIndexChanged(int value) { if (value >= 0 && !_relabel) Apply(); }
    string? StoryShown => StoryIndex > 0 && StoryIndex <= _storyNames.Count ? _storyNames[StoryIndex - 1] : null;
    public Func<IReadOnlyDictionary<string, string>>? StoryMap { get; set; }
    Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    string StoryOf(AgentReport r) => r.Story.Length > 0 ? r.Story : _map.GetValueOrDefault(r.Card, "No story");

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ArchiveToggleText), nameof(CanArchive), nameof(CanRestore))] public partial bool ShowArchived { get; set; }
    partial void OnShowArchivedChanged(bool value) { StoryIndex = 0; Apply(); }
    public string ArchiveToggleText => ShowArchived ? "← Back to reports" : $"Archive ({_archived.Count})";
    public bool CanArchive => !ShowArchived && StoryShown is not null;
    public bool CanRestore => ShowArchived;
    List<AgentReport> _archived = [];
    [RelayCommand] void ToggleArchived() => ShowArchived = !ShowArchived;

    [RelayCommand]
    void ArchiveStory()
    {
        if (StoryShown is not { } story) { Status = "Pick a story first."; return; }
        try
        {
            var n = ReportArchive.Archive(Folder, story, _all.Where(r => StoryOf(r) == story), _fileStore);
            Status = n == 0 ? $"Nothing to archive in {story}: its reports are QA or waiting for a decision." : $"Archived {n} {story} {(n == 1 ? "report" : "reports")}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Can't archive: {e.Message}"; }
        StoryIndex = 0;
        Reload();
    }

    [RelayCommand]
    void RestoreStory()
    {
        var story = StoryShown;
        try
        {
            var n = ReportArchive.Restore(Folder, _archived.Where(r => story is null || r.Story == story), _fileStore);
            Status = $"Restored {n} {(n == 1 ? "report" : "reports")}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Can't restore: {e.Message}"; }
        StoryIndex = 0;
        Reload();
    }

    public event Action<IReadOnlyList<AgentReport>>? Loaded;
    public Func<string, bool>? OpenCard { get; set; }

    public Func<string, string?>? ApproveCard { get; set; }
    public Func<string, string, string?>? SendCardBack { get; set; }
    [ObservableProperty] public partial string DecisionNotes { get; set; } = "";

    public string? LatestFor(string card) => (_all.FirstOrDefault(r => r.Card == card) ?? _archived.FirstOrDefault(r => r.Card == card))?.File;

    public async Task Show(string file)
    {
        await ReloadAsync();
        UnreadOnly = false;
        ShowArchived = _archived.Any(r => SameFile(r.File, file));
        KindIndex = 0;
        StoryIndex = 0;
        Selected = Reports.FirstOrDefault(r => SameFile(r.Report.File, file));
    }

    static bool SameFile(string a, string b) =>
        a == b || string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public Func<string>? CleanUpDone { get; set; }

    [RelayCommand]
    void CleanUp()
    {
        if (CleanUpDone is null) return;
        string said;
        try { said = CleanUpDone(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { said = $"Clean up stopped: {e.Message}"; }
        Reload();
        Status = said;
    }

    [RelayCommand]
    void Approve()
    {
        if (Selected is not { Pending: true } s) return;
        if (ApproveCard?.Invoke(s.Report.Card) is { } error) { Status = error; return; }
        Settle(s, DecisionReport.Approved);
    }

    public void ApprovedFromBoard(string card) => SettledFromBoard(card, DecisionReport.Approved, "");

    public void SettledFromBoard(string card, string decision, string notes)
    {
        var r = _all.Where(x => x.Card == card).OrderByDescending(x => x.Date, StringComparer.Ordinal).FirstOrDefault();
        if (r is null || !(r.Decision == DecisionReport.Pending || (r.Qa && r.Decision.Length == 0))) return;
        try { DecisionReport.Settle(_fileStore, r.File, decision, notes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Can't write the decision into {r.Id}: {e.Message}"; return; }
        Status = decision == DecisionReport.Approved ? $"{card} approved and moved to done." : decision == DecisionReport.SentBack ? $"{card} sent back." : $"{card} answered.";
        Reload();
    }

    [RelayCommand]
    void SendBack()
    {
        if (Selected is not { Pending: true } s) return;
        if (DecisionNotes.Trim().Length == 0) { Status = "Say what's wrong first: the agent works from your notes."; return; }
        if (SendCardBack?.Invoke(s.Report.Card, DecisionNotes) is { } error) { Status = error; return; }
        Settle(s, DecisionReport.SentBack);
    }

    void Settle(ReportRow row, string decision)
    {
        try { DecisionReport.Settle(_fileStore, row.Report.File, decision, DecisionNotes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Can't write the decision into {row.Report.Id}: {e.Message}"; return; }
        DecisionNotes = "";
        Status = decision == DecisionReport.Approved ? $"{row.Report.Card} approved and moved to done." : $"{row.Report.Card} sent back.";
        Reload();
    }

    readonly IShellOpen _shell;
    readonly IFileStore _fileStore;

    readonly IUiThread _ui;

    readonly IHubCli _hub;

    public ReportsViewModel(string folder, IShellOpen shell, IFileStore fileStore, IHubCli hub, IFileWatch? watch = null, IUiThread? ui = null, IUiTimers? timers = null, TimeProvider? clock = null)
    {

        _ui = ui ?? UiThreads.Real;

        _shell = shell;
        _clock = clock ?? TimeProvider.System;
        Folder = folder; _fileStore = fileStore; _hub = hub;
        _debounce = (timers ?? UiTimers.Real).Create(TimeSpan.FromMilliseconds(400), () => { _debounce!.Stop(); Reload(); });
        try
        {
            _fileStore.CreateDirectory(folder);
            _watch = (watch ?? DiskFileWatch.Instance).Watch(folder, "*.md");
            void Poke(FileChange e) { StallWatch.Shared.Count("Watch.Reports"); _ui.Post(() => { _debounce.Stop(); _debounce.Start(); }); }
            _watch.Changed += Poke;
        }
        catch (Exception e) { Status = $"Can't watch {folder}: {e.Message}"; }
        Reload();
    }

    List<AgentReport> _all = [];

    public void Reload() => _ = ReloadAsync();

    Task? _loading;
    bool _again;
    TaskCompletionSource? _next;

    public Task ReloadAsync()
    {
        if (_loading is { IsCompleted: false })
        {
            _again = true;
            return (_next ??= new TaskCompletionSource()).Task;
        }
        return _loading = LoadAll();
    }

    async Task LoadAll()
    {
        do
        {
            _again = false;
            var waiting = _next;
            _next = null;
            try { await LoadOnce(); }
            finally { waiting?.TrySetResult(); }
        } while (_again);
    }

    async Task LoadOnce()
    {
        var folder = Folder;
        var storyMap = StoryMap;
        List<AgentReport> all, archived;
        Dictionary<string, string>? map = null;
        try
        {
            (all, archived, map) = await Task.Run(() =>
            {
                Dictionary<string, string>? m = null;
                try { m = new Dictionary<string, string>(storyMap?.Invoke() ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return (ReportStore.List(folder, _fileStore), ReportArchive.List(folder, _fileStore), m);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Can't read {folder}: {e.Message}"; return; }
        using var timing = StallWatch.Shared.Section("Reports.Reload");
        _all = all;
        _archived = archived;
        if (map is not null) _map = map;
        OnPropertyChanged(nameof(ArchiveToggleText));
        if (ShowArchived && _archived.Count == 0) ShowArchived = false;
        Apply();
        Loaded?.Invoke(_all);
    }

    partial void OnUnreadOnlyChanged(bool value) => Apply();

    void Apply()
    {
        var keep = Selected?.Report.File;
        var source = ShowArchived ? _archived : _all;
        RelabelStories(source);
        RelabelKinds(source);
        OnPropertyChanged(nameof(CanArchive));
        var kind = KindShown;
        var story = StoryShown;
        var shown = source.Where(r => (kind is null || r.Kind == kind) && (story is null || StoryOf(r) == story) && (!UnreadOnly || !r.Read || r.File == keep)).ToList();
        Reports.Clear();
        foreach (var r in shown) Reports.Add(new ReportRow(r));
        Selected = Reports.FirstOrDefault(r => r.Report.File == keep);
        Count();
        HasReports = _all.Count > 0;
        if (_clock.GetUtcNow().UtcDateTime < _heldUntil) return;
        _summary = true;
        Status = _all.Count == 0 ? $"No reports yet. Card agents file them in {Folder} when they finish."
            : $"{_all.Count} {(_all.Count == 1 ? "report" : "reports")}, {Unread} unread · {Folder}";
        _summary = false;
    }

    public static TimeSpan Hold { get; set; } = TimeSpan.FromSeconds(8);
    DateTime _heldUntil;
    bool _summary;
    partial void OnStatusChanged(string value) => _heldUntil = _summary ? default : _clock.GetUtcNow().UtcDateTime + Hold;

    void RelabelKinds(List<AgentReport> source)
    {
        string[] labels = [$"{AllLabel} ({source.Count})", $"{FinishedLabel} ({source.Count(r => r.Kind == ReportKind.Finished)})",
            $"{InvestigationLabel} ({source.Count(r => r.Kind == ReportKind.Investigation)})", $"{QaLabel} ({source.Count(r => r.Kind == ReportKind.Qa)})"];
        var pick = KindIndex;
        _relabel = true;
        for (var i = 0; i < labels.Length; i++) if (Kinds[i] != labels[i]) Kinds[i] = labels[i];
        _relabel = false;
        if (KindIndex != pick) KindIndex = pick;
    }
    bool _relabel;

    void RelabelStories(List<AgentReport> source)
    {
        var pick = StoryShown;
        var groups = source.GroupBy(StoryOf).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        _relabel = true;
        _storyNames = groups.Select(g => g.Key).ToList();
        Stories.Clear();
        Stories.Add($"{AllStories} ({source.Count})");
        foreach (var g in groups) Stories.Add($"{g.Key} ({g.Count()})");
        StoryIndex = pick is not null && _storyNames.IndexOf(pick) is var i and >= 0 ? i + 1 : 0;
        _relabel = false;
    }

    void Count() => Unread = _all.Count(r => !r.Read);

    partial void OnSelectedChanged(ReportRow? value)
    {
        if (value is { Read: false }) SetRead(value, true);
    }

    void SetRead(ReportRow row, bool read)
    {
        try { ReportStore.SetRead(row.Report.File, read, _fileStore); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Can't mark {row.Report.Id}: {e.Message}"; return; }
        row.Read = read;
        var i = _all.FindIndex(r => r.File == row.Report.File);
        if (i >= 0) _all[i] = _all[i] with { Read = read };
        Count();
    }

    [RelayCommand]
    void ToggleRead()
    {
        if (Selected is { } s) SetRead(s, !s.Read);
    }

    [RelayCommand]
    void MarkAllRead()
    {
        foreach (var r in Reports.Where(r => !r.Read).ToList()) SetRead(r, true);
    }

    [RelayCommand]
    void ShowCard()
    {
        if (Selected?.Report.Card is not { Length: > 0 } card) return;
        if (OpenCard?.Invoke(card) != true) Status = $"{card} isn't on the board shown now.";
    }

    [RelayCommand]
    void OpenCommit(string? sha)
    {
        if (string.IsNullOrEmpty(sha) || Selected is not { } s) return;
        var repo = s.Report.Repo;
        if (repo.Length == 0 || !_fileStore.DirectoryExists(repo)) { Status = $"The report doesn't say which repo {sha} is in."; return; }
        if (GitHub.RepoOf(repo, _hub) is not { } gh) { Status = $"{repo} isn't on GitHub; {sha} is in its history."; return; }
        Open($"https://github.com/{gh.Owner}/{gh.Name}/commit/{sha}");
    }

    [RelayCommand]
    void OpenFile()
    {
        if (Selected is { } s) Open(s.Report.File);
    }

    void Open(string target)
    {
        if (!_shell.Open(target)) Status = $"Can't open {target}";
    }

    public void Dispose()
    {
        _watch?.Dispose();
        _debounce.Stop();
    }
}

public partial class ReportRow(AgentReport r) : ObservableObject
{
    public AgentReport Report { get; } = r;
    public string Heading => Report.Heading;
    public string Meta => string.Join(" · ", new[]
    {
        Report.Decision.Length > 0 ? "decision " + Report.Decision : Report.Cnr ? "could not reproduce" : Report.Kind switch { ReportKind.Qa => "QA · to check", ReportKind.Investigation => "investigation", _ => "" },
        Report.Date,
        Report.Commits.Count switch { 0 => "", 1 => "1 commit", var n => $"{n} commits" },
    }.Where(s => s.Length > 0));
    public string Body => Report.Body;
    public string? Folder => System.IO.Path.GetDirectoryName(Report.File);
    public IReadOnlyList<string> Commits => Report.Commits;
    public bool HasCommits => Report.Commits.Count > 0;
    public bool HasCard => Report.Card.Length > 0;
    public bool Pending => Report.Decision == DecisionReport.Pending || (Report.Qa && Report.Card.Length > 0 && Report.Decision.Length == 0);
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ReadLabel))] public partial bool Read { get; set; } = r.Read;
    public string ReadLabel => Read ? "Mark unread" : "Mark read";
}
