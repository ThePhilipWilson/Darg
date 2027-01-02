using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class AgentsViewModel : ObservableObject, IDisposable
{
    public Func<TestRunner?>? TestRuns { get; set; }

    readonly ProjectConfig project;
    readonly string _store;
    readonly string _reports;
    readonly string _artifacts, _mistakeLog;
    volatile List<string> _repos;
    int _reposLooking;

    public string MissingRepoText { get; }
    public bool HasMissingRepo => MissingRepoText.Length > 0;

    public IAgentLauncher? Launcher { get; set; }

    readonly IFileStore _fileStore;
    internal DesktopSeams Services { get; }

    public AgentsViewModel(ProjectConfig project, IShellOpen shell, IFileStore fileStore, IMachineReadings readings, DesktopSeams services, IFileWatch? files = null)
    {
        Services = services;
        _storeCache = new(services.StoreProbe, services.Files);
        _fileStore = fileStore;
        _files = files ?? DiskFileWatch.Instance;
        this.project = project;
        Shell = shell;
        _readings = readings;
        _store = AgentStore.Folder(project.Id.Length > 0 ? project.Id : "default", instanceFolder: Services.InstanceFolder, home: Services.Home);
        _reports = ReportStore.FolderFor(project.Id, instanceFolder: Services.InstanceFolder);
        _artifacts = ArtifactStore.Folder(project.Id.Length > 0 ? project.Id : "default", instanceFolder: Services.InstanceFolder);
        _mistakeLog = MistakeLog.PathFor(project.Id, instanceFolder: Services.InstanceFolder);
        _repos = project.ExistingRepos(Services.Files);
        MissingRepoText = MissingRepos.Say(MissingRepos.Of(project, _fileStore));
        SelectedRepo = RepoChoices.FirstOrDefault();
        Agents.CollectionChanged += (_, _) => { Resort(); CountRunning(); RefreshWasRunning(); };
        lock (Open) Open.Add(new(this));
        foreach (var r in AgentStore.List(_store, cache: _storeCache, files: Services.Files)) Add(new AgentViewModel(Services, r, _store, _fileStore), select: false);
        LoadWasRunning();
        _pending.AddRange(Agents.Where(a => a.IsPending).OrderBy(a => a.Created));
        if (_pending.Count > 0) Services.Ui.Post(() => { if (CardStillWorked is null) Fill(); }, UiPriority.Background);
        Selected = Agents.FirstOrDefault();
        ReloadFlows();
        foreach (var a in Agents.Where(a => a.CardId is null && a.Name.EndsWith('…')).ToList())
            if (a.Items.OfType<UserItem>().FirstOrDefault()?.Text is { } first) _ = Retitle(a, first);
        _follow = new(ReadStore, Follow, _ => { });
        WatchStore();
    }


    public static TimeSpan FollowAfter { get; set; } = TimeSpan.FromMilliseconds(400);
    IFileWatcher? _watch;
    readonly IFileWatch _files;
    IUiTimer? _followTimer;
    readonly BackgroundRead<(DateTime At, List<AgentRecord> Records)> _follow;
    readonly Dictionary<string, DateTime> _forgottenAt = [];

    (DateTime, List<AgentRecord>) ReadStore()
    {
        var at = Services.Clock.GetLocalNow().DateTime;
        return (at, AgentStore.List(_store, cache: _storeCache, files: Services.Files));
    }

    readonly StoreCache _storeCache;

    void WatchStore()
    {
        try
        {
            Services.Files.CreateDirectory(_store);
            _watch?.Dispose();
            _watch = _files.Watch(_store, subfolders: true);
            _watch.Changed += Poke;
            _watch.Lost += () => Services.Ui.Post(FollowSoon);
        }
        catch (Exception) { _watch?.Dispose(); _watch = null; }
    }

    void Poke(FileChange e)
    {
        if (!AgentStore.IsRecordChange(_store, e.Path)) return;
        StallWatch.Shared.Count("Watch.Agents");
        Services.Ui.Post(FollowSoon);
    }

    void FollowSoon()
    {
        if (_closed) return;
        _followTimer ??= Services.Timers.Create(FollowAfter, () => { _followTimer!.Stop(); _ = FollowNow(); });
        _followTimer.Stop();
        _followTimer.Start();
    }

    public Task FollowNow() => _closed ? Task.CompletedTask : _follow.Run();

    void Follow((DateTime At, List<AgentRecord> Records) read)
    {
        if (_closed) return;
        using var timing = StallWatch.Shared.Section("Agents.Follow");
        foreach (var (id, _) in _forgottenAt.Where(kv => kv.Value < read.At).ToList()) _forgottenAt.Remove(id);
        var changes = StoreFollow.Diff(read.Records, Agents.Where(a => !a.Gone).Select(a => a.Listed()), read.At, _forgottenAt, Machines.This(env: Services.Environment, instanceFolder: Services.InstanceFolder, files: Services.Files));
        if (changes.None) return;
        foreach (var r in changes.TakenOver)
            if (Find(r.Id) is { } live)
            {
                Replace(live, r);
                Find(r.Id)?.NoteTakenOver();
            }
        foreach (var id in changes.Removed)
            if (Find(id) is { } a && !Services.Files.Exists(AgentStore.PathOf(_store, id))) Drop(a);
        foreach (var r in changes.Changed)
            if (Find(r.Id) is { } old) Replace(old, r);
        foreach (var r in changes.Added.OrderBy(r => r.Updated))
        {
            var agent = new AgentViewModel(Services, r, _store, _fileStore);
            agent.ArrivedFromDisk();
            Wire(agent);
            var at = Agents.TakeWhile(a => a.SavedUpdated > r.Updated).Count();
            Agents.Insert(at, agent);
            if (agent.IsPending) { _pending.Add(agent); Fill(); }
            if (agent.CardId is not null) CardAgentChanged?.Invoke(agent);
        }
        AnyOutOfUsage = Agents.Any(a => a.CanContinueAfterReset);
        StoreFollowed?.Invoke(changes);
    }

    public event Action<StoreChanges>? StoreFollowed;

    void Drop(AgentViewModel a)
    {
        a.Gone = true;
        a.End();
        _running.Stopped(a.Id);
        Agents.Remove(a);
        Fill();
        if (Selected == a) Selected = Agents.FirstOrDefault();
        if (Shown == a) Shown = Selected;
        Forgotten?.Invoke(a);
        if (a.CardId is { } cardOf) CleanWorktrees(cardOf, [a]);
    }

    public Action<string>? WorktreeNote { get; set; }

    void CleanWorktrees(string cardId, IEnumerable<AgentViewModel> agents)
    {
        if (Agents.Any(x => x.CardId == cardId && x.IsLiveOnCard)) return;
        var repos = agents.Select(x => x.Cwd).Concat(project.ExistingRepos(Services.Files))
            .Where(r => !string.IsNullOrEmpty(r) && Repo.IsGit(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (repos.Count == 0) return;
        Task.Run(() =>
        {
            var card = CardIndex.Find(_fileStore, project.Boards, cardId)?.Card;
            if (card is not null && CardBranch.Named(card) is not null) return;
            var branch = card is null ? cardId.ToLowerInvariant() : CardBranch.Own(card);
            foreach (var repo in repos)
            {
                var r = CardWorktree.Remove(Services.Files, repo, branch, GitRunner.Default.Git);
                if (!r.Removed && r.Why.Length > 0) Services.Ui.Post(() => WorktreeNote?.Invoke(r.Why));
            }
        });
    }

    void Replace(AgentViewModel old, AgentRecord r)
    {
        var fresh = new AgentViewModel(Services, r, _store, _fileStore) { Compose = old.Compose, Unseen = old.Unseen };
        fresh.KeepAttachments(old);
        fresh.ArrivedFromDisk();
        Wire(fresh);
        old.Gone = true;
        old.End();
        var wasSelected = Selected == old;
        var wasShown = Shown == old;
        var i = Agents.IndexOf(old);
        if (i < 0) return;
        Agents[i] = fresh;
        if (wasSelected) Selected = fresh;
        if (wasShown) Shown = fresh;
        if (fresh.CardId is not null) CardAgentChanged?.Invoke(fresh);
    }

    async Task Retitle(AgentViewModel a, string firstMessage)
    {
        a.Name = await Task.Run(() => ChatTitle.Make(firstMessage, launcher: Launcher));
        a.Save();
    }

    public ObservableCollection<AgentViewModel> Agents { get; } = [];

    public void Close() => Dispose();
    public void Dispose()
    {
        _closed = true;
        if (Mascot is { } mascot) mascot.AskingChanged -= RefreshNeedingYou;
        if (OpenViews().FirstOrDefault() is { } other) Services.Ui.Post(() => other.Fill());
        _watch?.Dispose();
        _followTimer?.Stop();
        _diskTimer?.Stop();
        _worktrees?.Dispose();
        _follow.Dispose();
        foreach (var a in Agents.ToList()) a.Shut();
    }
    bool _closed;

    public ObservableCollection<AgentViewModel> Listed { get; } = [];

    [ObservableProperty] public partial bool SortByStatus { get; set; }
    partial void OnSortByStatusChanged(bool value) => Resort();

    [ObservableProperty] public partial bool NeedsYouOnly { get; set; }
    partial void OnNeedsYouOnlyChanged(bool value) => Resort();

    static int Rank(AgentViewModel a) => a.State switch
    {
        AgentState.NeedsYou => 0,
        AgentState.Starting or AgentState.Working => 1,
        AgentState.Pending => 2,
        AgentState.Exited => 3,
        AgentState.Idle => a.TurnFailed ? 3 : 4,
        _ => 5,
    };

    public Func<Dictionary<string, string>>? CardBoards { get; set; }
    public Func<string, Card?>? CardFromLastRead { get; set; }
    Dictionary<string, string> _cardBoards = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _shownBoards = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<AgentBoardTab> Tabs { get; } = [];
    public bool HasTabs => Tabs.Count > 2;
    public bool TabCtrl { get; set; }

    bool _noBoards;
    public ObservableCollection<AgentBoardTab> Choices { get; } = [];
    public bool ShowingAll => !_noBoards && _shownBoards.Count == 0;
    public string BoardsText => _noBoards ? "Boards: none" : _shownBoards.Count == 0 ? "Boards: all"
        : Choices.Count(c => c.Showing) is var n && n == 1 ? "Boards: " + Choices.First(c => c.Showing).Name : $"Boards: {n} of {Choices.Count}";

    bool InShownBoards(AgentViewModel a)
    {
        if (_noBoards) return false;
        if (_shownBoards.Count == 0) return true;
        if (a.CardId is null) return false;
        if (!_cardBoards.ContainsKey(a.CardId) && CardBoards is not null) _cardBoards = CardBoards();
        return _cardBoards.TryGetValue(a.CardId, out var b) && _shownBoards.Contains(b);
    }

    public void PickBoard(string? board, bool additive)
    {
        _noBoards = false;
        if (board is null) _shownBoards.Clear();
        else if (!additive) { _shownBoards.Clear(); _shownBoards.Add(board); }
        else if (!_shownBoards.Remove(board)) _shownBoards.Add(board);
        SyncTabs();
        Resort();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void ToggleAllBoards()
    {
        if (ShowingAll) _noBoards = true; else _noBoards = false;
        _shownBoards.Clear();
        SyncTabs();
        Resort();
    }

    public void ToggleBoard(string board)
    {
        var all = Choices.Select(c => c.Board!).ToList();
        if (ShowingAll) { foreach (var b in all) if (!string.Equals(b, board, StringComparison.OrdinalIgnoreCase)) _shownBoards.Add(b); }
        else if (_noBoards) { _noBoards = false; _shownBoards.Clear(); _shownBoards.Add(board); }
        else if (!_shownBoards.Remove(board)) _shownBoards.Add(board);
        if (_shownBoards.Count == 0) _noBoards = true;
        else if (all.All(b => _shownBoards.Contains(b))) _shownBoards.Clear();
        SyncTabs();
        Resort();
    }

    void SyncTabs()
    {
        var boards = _cardBoards.Values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var b in _shownBoards) if (!boards.Contains(b, StringComparer.OrdinalIgnoreCase)) boards.Add(b);
        var names = new[] { (string?)null }.Concat(boards).ToList();
        if (!names.SequenceEqual(Tabs.Select(t => t.Board)))
        {
            Tabs.Clear();
            foreach (var n in names) Tabs.Add(new AgentBoardTab(this, n));
            Choices.Clear();
            foreach (var t in Tabs.Where(t => t.Board is not null)) Choices.Add(t);
            OnPropertyChanged(nameof(HasTabs));
        }
        foreach (var t in Tabs) t.IsShown = !_noBoards && (t.Board is null ? _shownBoards.Count == 0 : _shownBoards.Contains(t.Board));
        foreach (var t in Choices) t.Showing = !_noBoards && (_shownBoards.Count == 0 || _shownBoards.Contains(t.Board!));
        OnPropertyChanged(nameof(ShowingAll));
        OnPropertyChanged(nameof(BoardsText));
    }

    void Resort()
    {
        var visible = Agents.Where(InShownBoards).Where(a => !NeedsYouOnly || a.State == AgentState.NeedsYou);
        var want = SortByStatus ? visible.OrderBy(Rank).ToList() : visible.ToList();
        foreach (var gone in Listed.Where(a => !want.Contains(a)).ToList()) Listed.Remove(gone);
        for (var i = 0; i < want.Count; i++)
        {
            if (i < Listed.Count && Listed[i] == want[i]) continue;
            var at = Listed.IndexOf(want[i]);
            if (at < 0) Listed.Insert(i, want[i]); else Listed.Move(at, i);
        }
    }

    [ObservableProperty] public partial MascotViewModel? Mascot { get; set; }
    [ObservableProperty] public partial ChatEntry? BenchChat { get; set; }

    [ObservableProperty] public partial AgentViewModel? Shown { get; set; }

    partial void OnBenchChatChanged(ChatEntry? value)
    {
        if (value is null || Mascot is null) return;
        Mascot.SelectedChat = value;
        Selected = null;
        Shown = Mascot.Agent;
    }

    partial void OnSelectedChanged(AgentViewModel? value)
    {
        if (value is null) return;
        BenchChat = null;
        Shown = value;
    }

    partial void OnShownChanged(AgentViewModel? value)
    {
        if (value is not null) value.Unseen = false;
    }

    [RelayCommand]
    void Forget(AgentViewModel? a)
    {
        if (a is null) return;
        a.Gone = true;
        a.End();
        _running.Stopped(a.Id);
        _forgottenAt[a.Id] = Services.Clock.GetLocalNow().DateTime;
        AgentStore.Delete(_store, a.Id, Services.StoreProbe, Services.Files);
        Agents.Remove(a);
        ClearQaWorktrees(a);
        Fill();
        AnyOutOfUsage = Agents.Any(x => x.CanContinueAfterReset);
        if (Selected == a) Selected = Agents.FirstOrDefault();
        if (Shown == a) Shown = Selected;
        Forgotten?.Invoke(a);
        WorktreesAfterForget(a);
    }

    public event Action<string>? QaWorktreesKept;
    public event Action<string>? QaWorktreesCleared;

    void ClearQaWorktrees(AgentViewModel a)
    {
        if (a.Purpose != AgentPurposes.Qa || a.CardId is null || string.IsNullOrEmpty(a.Cwd)) return;
        var (repo, id) = (a.Cwd, a.Id);
        Task.Run(() =>
        {
            try { return QaWorktrees.Clear(Services.Files, repo, id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return QaWorktrees.Outcome.None; }
        }).ContinueWith(t => Services.Ui.Post(() =>
        {
            if (t.Result.Kept.Count > 0) QaWorktreesKept?.Invoke(string.Join(" ", t.Result.Kept));
            QaWorktreesCleared?.Invoke(id);
        }), TaskScheduler.Default);
    }

    [RelayCommand]
    void ForgetChat(ChatEntry? c)
    {
        if (c is not null) Mascot?.ForgetChat(c.Id);
    }

    partial void OnMascotChanged(MascotViewModel? oldValue, MascotViewModel? newValue)
    {
        if (oldValue is not null) { oldValue.ChatForgotten -= LetGo; oldValue.ChatReloaded -= ShowReloaded; oldValue.AskingChanged -= RefreshNeedingYou; }
        if (newValue is not null) { newValue.ChatForgotten += LetGo; newValue.ChatReloaded += ShowReloaded; newValue.AskingChanged += RefreshNeedingYou; }
        RefreshNeedingYou();
    }

    void RefreshNeedingYou() => NeedingYou = Agents.Any(a => a.State == AgentState.NeedsYou) || Mascot?.AnyAsking(project.Id) == true;

    void ShowReloaded(AgentViewModel fresh)
    {
        if (Shown is { } shown && shown.Id == fresh.Id && shown != fresh) Shown = fresh;
    }

    void LetGo(string id)
    {
        if (Shown?.Id != id) return;
        BenchChat = null;
        Shown = null;
        Selected = Agents.FirstOrDefault();
    }

    public event Action<AgentViewModel>? Forgotten;

    [RelayCommand]
    void CloseIdle()
    {
        foreach (var a in Agents.Where(a => a.State == AgentState.Idle && !a.InBackground).ToList()) a.CloseSession();
    }

    public const string ContinueMessage = "Carry on with what you were doing where you left off: check what you had already done before going on.";

    bool CanContinue(AgentViewModel a) =>
        a.State == AgentState.Saved && !a.Gone && !a.OnOtherMachine && !a.LimitHit && a.ContinueAt is null
        && !a.EndedInError && !IsFinished(a);

    [RelayCommand(CanExecute = nameof(AnyToContinue))]
    void ContinueSaved()
    {
        CheckDisk(); CheckMemory();
        var free = _diskHold || _memHold ? 0
            : Math.Min(AgentCap.Free(project.MaxAgents, Running()), AgentCap.Free(AgentCap.InstanceMax, RunningEverywhere()));
        foreach (var a in Agents.Where(CanContinue).ToList())
        {
            if (free > 0 && !_pending.Any(p => p.IsPending)) { free--; a.Say("↻ Carry on", ContinueMessage); continue; }
            if (a.SayWhenFree("↻ Carry on", ContinueMessage)) _pending.Add(a);
        }
        Fill();
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ContinueSavedText))] [NotifyCanExecuteChangedFor(nameof(ContinueSavedCommand))]
    public partial int ToContinue { get; set; }

    public string ContinueSavedText => ToContinue == 0 ? "▶ Continue all" : $"▶ Continue all ({ToContinue})";

    bool AnyToContinue() => ToContinue > 0;

    [RelayCommand]
    void ClearFinished()
    {
        foreach (var a in Agents.Where(IsFinished).ToList()) Forget(a);
    }

    public bool IsFinished(AgentViewModel a) =>
        a.IsDone || (a.State == AgentState.Saved && a.CardDone && a.FinishedTurn)
        || (Replaced(a) && Stopped(a)) || TaskOver(a);

    bool TaskOver(AgentViewModel a) => IsTask(a) && Stopped(a) && !_held.Contains(a.Id) && !a.CutOff && !a.LeftCutOff;

    static bool IsTask(AgentViewModel a) =>
        a.CardId is not null && a.Purpose is AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa or AgentPurposes.Improve;

    static bool Stopped(AgentViewModel a) =>
        a.State is AgentState.Idle or AgentState.Saved && !a.IsLiveOnCard && !a.EndedInError;

    readonly HashSet<string> _held = [];

    public void Hold(AgentViewModel a) => _held.Add(a.Id);

    public void Release(AgentViewModel? a)
    {
        if (a is null || !_held.Remove(a.Id)) return;
        if (Agents.Contains(a) && TaskOver(a)) Forget(a);
    }

    public bool Replaced(AgentViewModel a) =>
        a.CardId is not null && a.Purpose is null or AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa or AgentPurposes.Improve
        && Agents.Any(b => b != a && b.CardId == a.CardId && b.Purpose is AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa && b.Created > a.Created);

    void ForgetReplacedBy(AgentViewModel newer)
    {
        foreach (var a in Agents.Where(a => a != newer && a.CardId == newer.CardId && a.Purpose is null or AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa or AgentPurposes.Improve).ToList())
        {
            if (Stopped(a)) Forget(a);
            else if (a.IsLiveOnCard) _goWhenFinished.Add(a.Id);
        }
    }


    readonly HashSet<string> _goWhenFinished = [];

    public void Reported(IEnumerable<AgentReport> reports)
    {
        foreach (var r in reports.Where(r => !r.Qa))
            foreach (var a in Agents.Where(a => Wrote(a, r)).ToList())
            {
                _goWhenFinished.Add(a.Id);
                if (Finished(a)) Forget(a);
            }
    }


    public int CardFinished(string cardId)
    {
        var gone = 0;
        foreach (var a in Agents.Where(a => a.CardId == cardId).ToList())
        {
            if (a.IsLiveOnCard) { _goWhenFinished.Add(a.Id); continue; }
            Forget(a);
            gone++;
        }
        CleanWorktrees(cardId, []);
        return gone;
    }

    public int ClearDoneCards(IEnumerable<string> doneCardIds) =>
        doneCardIds.Distinct().Sum(CardFinished);

    static bool Wrote(AgentViewModel a, AgentReport r)
    {
        if (r.Agent.Length > 0) return a.Id == r.Agent;
        if (r.Card.Length == 0 || a.CardId != r.Card) return false;
        try { return a.Created <= a.Services.Files.CreatedUtc(r.File).ToLocalTime(); }
        catch (IOException) { return false; }
    }

    static bool Finished(AgentViewModel a) => a.IsDone || (a.State == AgentState.Saved && a.FinishedTurn);

    public Func<string, string?>? QueueOf { get; set; }

    [ObservableProperty] public partial bool AnyOutOfUsage { get; set; }

    [RelayCommand]
    void ContinueAll()
    {
        foreach (var a in Agents.Where(a => a.CanContinueAfterReset).ToList()) a.ContinueAfterReset();
    }

    public IShellOpen Shell { get; }

    void Add(AgentViewModel agent, bool select)
    {
        agent.Shell = Shell;
        using (StallWatch.Shared.Section("Agents.Wire")) Wire(agent);
        using var listing = StallWatch.Shared.Section("Agents.List");
        if (select) { Agents.Insert(0, agent); Selected = agent; }
        else Agents.Add(agent);
    }

    void Wire(AgentViewModel agent)
    {
        agent.Shell = Shell;
        agent.StoreFolder ??= _store;
        agent.McpArgs ??= McpLaunch;
        agent.Launcher ??= Launcher;
        agent.MistakeLogFile ??= _mistakeLog;
        agent.ProjectName ??= project.Name;
        agent.ProjectId ??= project.Id;
        agent.QueueOf ??= card => QueueOf?.Invoke(card);
        agent.AutoContinue ??= () => project.AutoContinue == true || agent.CardId is { } card && QueueOf?.Invoke(card) is not null;
        agent.WaitInLine ??= a => { if (!_pending.Contains(a)) _pending.Add(a); Fill(); };
        if (agent.CardId is not null) agent.CardBranchOf ??= () => CardBranchOf(agent);
        agent.CardDone = IsCardDone(agent.CardId);
        agent.OpenCard = id => OpenCard?.Invoke(id) == true;
        agent.TestRuns ??= () => TestRuns?.Invoke();
        NoteRunning(agent);
        agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentViewModel.State) or nameof(AgentViewModel.Background) or nameof(AgentViewModel.SessionId))
            {
                NoteRunning(agent);
                RefreshWasRunning();
            }
            if (e.PropertyName == nameof(AgentViewModel.CanContinueAfterReset)) AnyOutOfUsage = Agents.Any(a => a.CanContinueAfterReset);
            if (e.PropertyName is nameof(AgentViewModel.CardDone) or nameof(AgentViewModel.CanContinueAfterReset)) CountRunning();
            if (e.PropertyName is nameof(AgentViewModel.State) or nameof(AgentViewModel.TurnFailed) && (SortByStatus || NeedsYouOnly)) Resort();
            if (e.PropertyName is nameof(AgentViewModel.State) or nameof(AgentViewModel.TurnFailed) or nameof(AgentViewModel.Background) && agent.CardId is not null) CardAgentChanged?.Invoke(agent);
            if (e.PropertyName != nameof(AgentViewModel.State)) return;
            if (_goWhenFinished.Contains(agent.Id) && Finished(agent) || TaskOver(agent)) Services.Ui.Post(() => { if (Agents.Contains(agent) && (Finished(agent) && _goWhenFinished.Contains(agent.Id) || TaskOver(agent))) Forget(agent); });
            RefreshNeedingYou();
            CountRunning();
            FillLater();
            if (agent.State == AgentState.NeedsYou) AgentNeedsYou?.Invoke(agent);
            if (agent != Shown && agent.State is AgentState.NeedsYou or AgentState.Idle or AgentState.Exited) agent.Unseen = true;
        };
        agent.Notify += (what, detail) => Notify?.Invoke(agent, what, detail);
        agent.AsksSettled += () => AsksSettled?.Invoke(agent);
    }

    CardBranchAt? CardBranchOf(AgentViewModel a)
    {
        if (a.CardId is not { } id || !Repo.IsGit(a.Cwd)) return null;
        var card = CardFromLastRead?.Invoke(id) ?? CardIndex.Find(_fileStore, project.Boards, id)?.Card;
        return new(a.Cwd, card is null ? id.ToLowerInvariant() : CardBranch.Of(card), project.GitHub, Services.Hub, Core.Projects.Commits.For(project, a.Cwd));
    }

    public void SaveAll() { foreach (var a in Agents) a.Save(); }

    public Func<IReadOnlySet<string>>? DoneCardIds { get; set; }
    bool IsCardDone(string? cardId) => cardId is not null && DoneCardIds?.Invoke().Contains(cardId) == true;
    public Func<string, bool>? OpenCard { get; set; }

    public Func<string, bool>? CardStillWorked { get; set; }

    void ResumeCutOff()
    {
        if (CardStillWorked is null || _closed) return;
        foreach (var a in Agents.Where(a => a.CutOff).ToList())
            a.SeeToCutOff(!Replaced(a) && CardStillWorked(a.CardId!));
    }

    public Func<bool>? BoardsRead { get; set; }

    public void RefreshCards()
    {
        if (BoardsRead?.Invoke() == false) return;
        using var timing = StallWatch.Shared.Section("Agents.RefreshCards");
        if (CardBoards is not null) { _cardBoards = CardBoards(); SyncTabs(); Resort(); }
        var done = DoneCardIds?.Invoke();
        foreach (var a in Agents) if (a.CardId is not null) a.CardDone = done?.Contains(a.CardId) == true;
        ForgetFlowAgentsOnDoneCards();
        ResumeCutOff();
        Fill();
        foreach (var a in Agents.Where(TaskOver).ToList()) Forget(a);
    }
    void ForgetFlowAgentsOnDoneCards()
    {
        foreach (var a in Agents.Where(a => a.Purpose == AgentPurposes.Flow && a.CardDone).ToList())
        {
            if (a.IsLiveOnCard) _goWhenFinished.Add(a.Id);
            else Forget(a);
        }
    }

    [ObservableProperty] public partial AgentViewModel? Selected { get; set; }
    [ObservableProperty] public partial string NewPrompt { get; set; } = "";
    [ObservableProperty] public partial string FlowTask { get; set; } = "";
    public Action? ShowAgents { get; set; }
    public string Folder => SelectedRepo?.Path ?? project.WorkingFolder(home: Services.Home, files: Services.Files);
    public IReadOnlyList<RepoChoice> RepoChoices => _repoChoices ??= project.ExistingRepos(Services.Files).Select(r => new RepoChoice(r)).ToList();
    IReadOnlyList<RepoChoice>? _repoChoices;
    public bool HasRepoChoice => RepoChoices.Count > 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Folder))] public partial RepoChoice? SelectedRepo { get; set; }
    [ObservableProperty] public partial bool NeedingYou { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AnyRunning))] public partial int RunningCount { get; set; }
    public bool AnyRunning => RunningCount > 0;
    void CountRunning()
    {
        RunningCount = Running();
        ToContinue = Agents.Count(CanContinue);
    }
    int Running() => Agents.Count(a => a.Working);

    readonly List<AgentViewModel> _pending = [];
    static bool _filling;
    static readonly List<WeakReference<AgentsViewModel>> Open = [];

    static List<AgentsViewModel> OpenViews()
    {
        lock (Open)
        {
            Open.RemoveAll(w => !w.TryGetTarget(out var v) || v._closed);
            return [.. Open.Select(w => w.TryGetTarget(out var v) ? v : null).OfType<AgentsViewModel>()];
        }
    }

    public static int RunningEverywhere() => OpenViews().Sum(v => v.Running());

    public IReadOnlyList<AgentViewModel> Pending => _pending.Where(a => a.IsPending).ToList();

    bool HeldByInstance() => !_diskHold && !_memHold && _pending.Any(a => a.IsPending)
        && AgentCap.Free(project.MaxAgents, Running()) > 0;

    void Fill(bool readDisk = false)
    {
        if (_filling || _closed) return;
        _filling = true;
        try
        {
            var views = OpenViews();
            if (!views.Contains(this)) views.Add(this);
            foreach (var v in views)
            {
                v._pending.RemoveAll(a => !a.IsPending || !v.Agents.Contains(a));
                if ((v == this && readDisk) || !v._diskRead) v.CheckDisk();
                v.CheckMemory();
            }
            var room = views.SelectMany(v => v._pending.Take(v._diskHold || v._memHold ? 0 : AgentCap.Free(v.project.MaxAgents, v.Running()))
                    .Select((a, i) => (View: v, Agent: a, Place: i)))
                .OrderBy(x => x.Agent.Created).ThenBy(x => x.Place)
                .Take(AgentCap.Free(AgentCap.InstanceMax, views.Sum(v => v.Running())))
                .ToList();
            foreach (var (view, next, _) in room)
            {
                view._pending.Remove(next);
                next.Go();
            }
            var everywhere = views.Sum(v => v.Running());
            foreach (var v in views) v.TellPlaces(everywhere);
        }
        finally { _filling = false; }
    }

    void TellPlaces(int everywhere)
    {
        var running = Running();
        var free = AgentCap.Free(project.MaxAgents, running);
        for (var i = 0; i < _pending.Count; i++)
        {
            _pending[i].PendingPlace = i + 1;
            var why = _diskHold && _disk is { } d ? DiskSpace.Why(d.Drive, d.Free)
                : _memHold && _mem is { } m ? MemoryCharge.Why(m)
                : i >= free || AgentCap.Of(AgentCap.InstanceMax) is null ? AgentCap.Why(project.MaxAgents, running)
                : AgentCap.WhyInstance(everywhere);
            _pending[i].Activity = why;
            _pending[i].Stages.Wait(why, i + 1);
        }
    }

    bool _fillPosted;

    void FillLater()
    {
        if (_fillPosted || _closed) return;
        _fillPosted = true;
        Services.Ui.Post(() => { _fillPosted = false; Fill(); });
    }

    (string Drive, long Free)? _disk;
    bool _diskHold;
    bool _diskRead;
    IUiTimer? _diskTimer;
    public int DiskChecks { get; private set; }

    readonly IMachineReadings _readings;
    double? _mem;
    bool _memHold;

    void CheckMemory()
    {
        _mem = _readings.CommitPercent();
        _memHold = MemoryCharge.Holds(_mem);
    }

    [ObservableProperty] public partial string DiskLine { get; set; } = "";

    void CheckDisk()
    {
        DiskChecks++;
        _diskRead = true;
        ReadDiskLater(() => DiskPaths(project));
        ShowDisk();
    }

    Func<ProjectConfig, string[]> DiskPaths => Services.DiskPaths ?? (p => [p.WorkingFolder(Services.Home, Services.Files), ProjectData.Root(p.Id, Services.InstanceFolder)]);

    void ShowDisk()
    {
        _diskHold = DiskSpace.Holds(_disk?.Free);
        DiskLine = _disk is { } d ? DiskSpace.Line(d.Drive, d.Free) : "";
    }

    bool _diskReading;

    void ReadDiskLater(Func<string[]> paths)
    {
        if (_diskReading) return;
        _diskReading = true;
        _ = Task.Run(() => { try { return DiskSpace.Lowest(paths(), _readings); } catch (Exception) { return null; } })
            .ContinueWith(t => Services.Ui.Post(() =>
            {
                _diskReading = false;
                if (_closed) return;
                var held = _diskHold;
                if (t.Result is { } read) _disk = read;
                ShowDisk();
                if (held != _diskHold) Fill();
            }), TaskScheduler.Default);
    }

    public void WatchDisk()
    {
        CheckDisk();
        _diskTimer ??= Services.Timers.Create(DiskSpace.Every, () => Fill(readDisk: true));
        _diskTimer.Start();
    }

    public void CapChanged() => Fill();

    public void AutoContinueChanged()
    {
        if (project.AutoContinue != true) return;
        foreach (var a in Agents.Where(a => a.CanContinueAfterReset && !a.OnOtherMachine).ToList()) a.ContinueAfterReset();
    }
    public event Action<AgentViewModel>? AgentNeedsYou;
    public event Action<AgentViewModel, string, string>? Notify;
    public event Action<AgentViewModel>? AsksSettled;
    public event Action<AgentViewModel>? CardAgentChanged;
    public AgentViewModel? Find(string id) => Agents.FirstOrDefault(a => a.Id == id);
    public AgentViewModel? AskerOf(string cardId, string? agentId) =>
        (agentId is { } id ? Find(id) : null) ?? Agents.Where(a => a.CardId == cardId && a.SessionId is not null).MaxBy(a => a.Created);
    public List<LeavingAgent> LeavingAgents() => [.. Agents.Select(a => a.Leaving()).OfType<LeavingAgent>()];

    public Task<LeavingWaitResult> WaitForTurns(TimeSpan? limit = null, CancellationToken stop = default,
        Action<IReadOnlyList<LeavingAgent>>? changed = null) => LeavingWait.Run(LeavingAgents, limit, stop, changed);

    public AgentViewModel? ForCard(string cardId) =>
        Agents.FirstOrDefault(a => a.CardId == cardId && a.IsLiveOnCard);
    public bool QaRunningFor(string cardId) =>
        Agents.Any(a => a.CardId == cardId && a.Purpose == AgentPurposes.Qa && a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending);

    public ObservableCollection<Flow> Flows { get; } = [];
    [ObservableProperty] public partial Flow? SelectedFlow { get; set; }

    public string FlowProject => project.Id.Length > 0 ? project.Id : "default";

    public void ReloadFlows()
    {
        List<Flow> read = [];
        try { read = FlowStore.ForProject(FlowProject, _fileStore, Services.InstanceFolder); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
        ShowFlows(read);
    }

    public void ShowFlows(IEnumerable<Flow> flows)
    {
        var keep = SelectedFlow?.Name;
        Flows.Clear();
        foreach (var f in flows) Flows.Add(f);
        SelectedFlow = Flows.FirstOrDefault(f => f.Name == keep) ?? Flows.FirstOrDefault();
    }

    [RelayCommand]
    void NewFlow(string? which)
    {
        var words = (which ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        GenerateFlow(words.Contains("art") ? FlowKind.Art : FlowKind.Basic, words.Contains("shared"), FlowTask);
        FlowTask = "";
        ShowAgents?.Invoke();
    }

    public AgentViewModel GenerateFlow(FlowKind kind, bool shared, string description)
    {
        var sharedFolder = FlowStore.Folder(instanceFolder: Services.InstanceFolder);
        var own = FlowStore.ProjectFolder(FlowProject, instanceFolder: Services.InstanceFolder);
        try { Services.Files.CreateDirectory(shared ? sharedFolder : own); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        List<string> others = [sharedFolder, .. Services.Files.DirectoryExists(own) ? [own] : Array.Empty<string>()];
        List<ToolConfig> tools = [];
        try { tools = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files).ToolsOrDefaults(Services.Environment, Services.Files); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
        var prompt = FlowGenerator.Prompt(project.Name, kind, description, shared ? sharedFolder : own, shared, others, tools);
        var what = (kind == FlowKind.Art ? "art flow" : "flow") + (shared ? " for all projects" : "");
        var a = Start(prompt, Folder, name: description.Trim().Length > 0 ? $"New {what}: {ChatTitle.Guess(description)}" : $"New {what}",
            dirs: others);
        a.TurnEnded += _ => Services.Ui.Post(ReloadFlows);
        return a;
    }

    public AgentViewModel? PlannerFor(string file) =>
        Agents.Where(a => a.Purpose == AgentPurposes.Plan && string.Equals(a.Plan, file, StringComparison.OrdinalIgnoreCase)).MaxBy(a => a.Created);

    public IEnumerable<string> PlanFiles => Agents.Where(a => a.Purpose == AgentPurposes.Plan && a.Plan is not null).Select(a => a.Plan!);

    public AgentViewModel StartPlanner(string prompt, string file, string name, string idea, IReadOnlyList<string> dirs)
    {
        var a = Start(prompt, Folder, name: name, job: new AgentJob(JobKinds.Plan, idea), dirs: dirs, purpose: AgentPurposes.Plan);
        a.Plan = file;
        a.Save();
        return a;
    }

    public AgentViewModel? AdoptPlanner(string file, string sessionId, string name, IReadOnlyList<string> dirs)
    {
        if (_closed) return null;
        var id = NewId();
        var folder = project.WorkingFolder(home: Services.Home, files: Services.Files);
        var now = Services.Clock.GetLocalNow().DateTime;
        var record = new AgentRecord
        {
            Id = id, Name = name, Cwd = folder, Purpose = AgentPurposes.Plan, Plan = file, SessionId = sessionId, Created = now, Updated = now,
            Args = [.. ArtifactArgs(id), .. RepoArgs(folder), .. dirs.SelectMany(d => new[] { "--add-dir", d })],
            Items = [new ItemRecord { Kind = "note", Text = $"The planner chat {Path.GetFileName(file)} names (session {sessionId}). Send a message to carry it on." }],
        };
        var agent = new AgentViewModel(Services, record, _store, _fileStore);
        Add(agent, select: false);
        agent.Save();
        return agent;
    }

    [RelayCommand]
    void EditFlows()
    {
        ReloadFlows();
        var folder = SelectedFlow?.File is { } f ? Path.GetDirectoryName(f) ?? FlowStore.Folder(instanceFolder: Services.InstanceFolder) : FlowStore.Folder(instanceFolder: Services.InstanceFolder);
        Shell.Open(folder);
    }

    [RelayCommand]
    void EditProfiles()
    {
        ModelProfiles.Load(Services.InstanceFolder, Services.Files);
        Shell.Open(ModelProfiles.FilePath(instanceFolder: Services.InstanceFolder));
    }

    [RelayCommand]
    void StartFlow()
    {
        var task = FlowTask.Trim();
        if (task.Length == 0 || SelectedFlow is null) return;
        RunFlow(SelectedFlow, task, name: ChatTitle.Guess(task), cwd: Folder);
        FlowTask = "";
        ShowAgents?.Invoke();
    }

    public FlowRun RunFlow(Flow flow, string task, string name, string? cwd = null, string? cardId = null, AgentJob? job = null, string? branch = null, Func<string>? checkerNotes = null)
    {
        if (checkerNotes is null && cardId is not null && cwd is not null)
        {
            var at = branch ?? cardId.ToLowerInvariant();
            checkerNotes = () => TestWeakening.Section(TestWeakening.Read(GitRunner.Default, cwd, cardId, at));
        }
        var run = new FlowRun(flow, task, (r, stage, prompt) =>
        {
            var s = flow.Stages[stage];
            var stageJob = (job ?? new AgentJob(JobKinds.Flow, task)) with
            {
                Kind = JobKinds.Flow, Role = s.Role, Text = $"Role: {s.Role}\n{s.Brief.Trim()}\n\nThe task:\n{(job?.Text ?? task).Trim()}",
            };
            var a = Start(prompt, cwd, cardId, $"{name} · {s.Role}", stageJob, purpose: AgentPurposes.Flow);
            a.Flow = r;
            return a;
        }, checkerNotes, act => Services.Ui.Post(act));
        run.Begin();
        return run;
    }

    [RelayCommand]
    void StartAgent()
    {
        var prompt = NewPrompt.Trim();
        if (prompt.Length == 0) return;
        Start(prompt, Folder, purpose: AgentPurposes.Chat);
        NewPrompt = "";
        NewAgentStarted?.Invoke();
    }
    public event Action? NewAgentStarted;

    public AgentViewModel Start(string prompt, string? cwd = null, string? cardId = null, string? name = null, AgentJob? job = null, string? id = null,
        IReadOnlyList<string>? dirs = null, string? purpose = null)
    {
        using var timing = StallWatch.Shared.Section("Agents.Start");
        id ??= NewId();
        job ??= new AgentJob(JobKinds.Chat, prompt);
        if (_closed)
        {
            var gate = new TaskCompletionSource<ProfilePick?>();
            var never = new AgentViewModel(Services, _fileStore, project.WorkingFolder(home: Services.Home, files: Services.Files), prompt, cardId, name ?? ChatTitle.Guess(prompt), id: id, profile: ProfilePicking.Of(gate.Task)) { Purpose = purpose };
            never.Shut();
            gate.SetResult(null);
            return never;
        }
        var forJob = job with { Project = job.Project ?? project.Id, Purpose = job.Purpose ?? purpose, FavourSonnet = project.FavourSonnet == true };
        var pick = StallWatch.Shared.Section("Agents.Pick");
        var profile = ModelProfiles.StartPick(forJob, () => ModelProfiles.Load(Services.InstanceFolder, Services.Files), launcher: Launcher);
        pick.Dispose();
        var folder = string.IsNullOrWhiteSpace(cwd) ? project.WorkingFolder(home: Services.Home, files: Services.Files) : cwd;
        using (StallWatch.Shared.Section("Agents.Checks")) { CheckDisk(); CheckMemory(); }
        var wait = _diskHold || _memHold || AgentCap.MustWait(project.MaxAgents, Running(), _pending.Count(a => a.IsPending))
            || AgentCap.InstanceFull(RunningEverywhere()) || OpenViews().Any(v => v != this && v.HeldByInstance());
        List<string> args;
        Task<IReadOnlyList<string>?> prepared;
        using (StallWatch.Shared.Section("Agents.Args"))
        {
            args = [.. ArtifactArgs(id, out var folders), .. RepoArgs(folder), .. (dirs ?? []).SelectMany(d => new[] { "--add-dir", d })];
            prepared = folders.ContinueWith(_ => McpPrepared(), TaskScheduler.Default);
        }
        var made = StallWatch.Shared.Section("Agents.New");
        var agent = new AgentViewModel(Services, _fileStore, folder, prompt, cardId, name ?? ChatTitle.Guess(prompt),
            args: args, id: id, profile: profile, mcp: McpLaunch,
            pending: wait, prepared: prepared, launcher: Launcher)
            { StoreFolder = _store, Purpose = purpose };
        made.Dispose();
        using (StallWatch.Shared.Section("Agents.Add")) Add(agent, select: true);
        if (wait) { _pending.Add(agent); Fill(); }
        if (cardId is not null && purpose is AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa)
            using (StallWatch.Shared.Section("Agents.ForgetReplaced")) ForgetReplacedBy(agent);
        agent.Save();
        if (name is null) _ = Retitle(agent, prompt);
        return agent;
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..10];

    IReadOnlyList<string> McpLaunch() => McpServers.LaunchArgs(project, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment, Services.Files, Services.Clock, ArtifactHost.Server?.McpUrl));

    IReadOnlyList<string>? McpPrepared()
    {
        try { return McpLaunch(); } catch (Exception) { return null; }
    }

    List<string> RepoArgs(string cwd)
    {
        if (Interlocked.Exchange(ref _reposLooking, 1) == 0)
            _ = Task.Run(() => { try { _repos = project.ExistingRepos(Services.Files); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); } finally { _reposLooking = 0; } });
        try { return ProjectConfig.OthersOf(_repos, cwd).SelectMany(r => new[] { "--add-dir", r }).ToList(); }
        catch (Exception) { return []; }
    }

    List<string> ArtifactArgs(string agentId) => ArtifactArgs(agentId, out _);

    List<string> ArtifactArgs(string agentId, out Task made)
    {
        made = Task.CompletedTask;
        try
        {
            var dir = Path.Combine(_artifacts, FileNames.Safe(agentId));
            var logPath = _mistakeLog;
            var reportsFolder = _reports;
            var projectName = project.Name;
            made = Task.Run(() =>
            {
                try { Services.Files.CreateDirectory(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                try { MistakeLog.Ensure(logPath, projectName, _fileStore); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                try { Services.Files.CreateDirectory(reportsFolder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            });
            var git = " " + FettleRules.DargIsDargs + " " + FettleRules.MainCheckout + " " + AgentShell.Briefing;
            return ["--add-dir", dir, "--add-dir", Path.GetDirectoryName(logPath)!, "--add-dir", reportsFolder, "--append-system-prompt",
                ArtifactStore.Briefing(dir) + " " + MistakeLog.Briefing(logPath) + " " + Decisions.Briefing + " " + Principles.Briefing + git];
        }
        catch (Exception) { return []; }
    }

    public static string CardPrompt(string projectName, Card card, string file, IReadOnlyList<string>? alongside = null, string? repo = null, string? commits = null,
        string? finish = null, IReadOnlyList<string>? blockers = null, IReadOnlyList<string>? plan = null, string? projectId = null)
    {
        var lines = new List<string> { $"Work on this card from the {projectName} board.", "", $"{card.Id}: {card.Title}" };
        if (card.IsBug) lines.Add("Type: Bug. First check it still happens (if it doesn't, see CNR below). Find the cause before changing anything. " + ReportStore.BugSteps);
        else if (!card.Kind.Equals(CardTypes.Task, StringComparison.OrdinalIgnoreCase)) lines.Add($"Type: {card.Kind}");
        if (card.Labels.Count > 0) lines.Add($"Labels: {string.Join(", ", card.Labels)}");
        if (card.Priority.Length > 0) lines.Add($"Priority: {card.Priority}");
        lines.Add($"Card file: {file}");
        if (card.Description.Length > 0) { lines.Add(""); lines.Add(card.Description); }
        if (blockers is { Count: > 0 }) { lines.Add(""); lines.AddRange(blockers); }
        if (plan is { Count: > 0 }) { lines.Add(""); lines.AddRange(plan); }
        lines.Add("");
        lines.Add("Read the project's CLAUDE.md first. Use AskUserQuestion when a choice is mine to make. " +
                  "When you stop, say what is done and what is left. " + (finish ??
                  "When the work is finished and pushed, move the card to done yourself: " +
                  "set its Status to the board's last column (Completed if the board has no done column), add a Done line with today's date, " +
                  "and take its Rank line out, so Darg places it in that column. Leave the card where it is while work is left."));
        if (projectId is not null) lines.Add(FollowUpCards.Rules(projectId, card.Id));
        lines.Add(CardWait.Rules(file));
        if (commits is not null) lines.Add(commits + " This is Darg's rule for that folder and wins over any general one.");
        if (alongside is { Count: > 0 })
        {
            lines.Add("");
            lines.Add($"Other agents are working on {string.Join(", ", alongside)} in the same folder at the same time. " +
                      "Change only what this card needs, expect files you didn't touch to change under you, " +
                      "and stage and commit only the files you changed yourself.");
        }
        if (repo is not null) lines.AddRange(CardBranch.Rules(card, repo, alongside is { Count: > 0 }));
        return string.Join(Environment.NewLine, lines);
    }
}

public enum AgentState { Starting, Working, NeedsYou, Idle, Exited, Saved, Pending }

public partial class AgentViewModel : ObservableObject, IPictureTarget
{
    internal DesktopSeams Services { get; }

    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };
    readonly Dictionary<string, ToolItem> _tools = [];
    readonly Dictionary<string, (TestRunner Runner, TestRun Run)> _testRuns = [];
    AgentSession? _session;

    public Func<TestRunner?>? TestRuns { get; set; }

    void WatchTests(ToolCall c)
    {
        if (c.Name is not ("PowerShell" or "Bash") || c.Input["command"]?.GetValue<string>() is not { } command || !TestRunner.IsTestCommand(command)) return;
        if (TestRuns?.Invoke() is not { } runner) return;
        var why = c.Input["description"] is JsonValue d && d.TryGetValue<string>(out var said) && said.Trim().Length > 0 ? said.Trim()
            : CardId is { } card ? $"run by the agent while working on {card}" : "run by the agent in its own shell";
        var target = TestRunnerViewModel.Parse(command.ReplaceLineEndings(" "));
        try { _testRuns[c.Id] = (runner, runner.Watch(new TestRunRequest(ProjectId ?? Project ?? "", $"Agent {Name}", why, target, Cwd))); }
        catch (InvalidOperationException) { }
    }

    void SettleTests(ToolResult r)
    {
        if (!_testRuns.Remove(r.ToolUseId, out var w)) return;
        w.Runner.Feed(w.Run, r.Text);
        w.Runner.Settle(w.Run, r.IsError);
    }

    public ObservableCollection<TranscriptItem> Items { get; } = [];
    public string Id { get; private init; } = Guid.NewGuid().ToString("N")[..10];
    public string? CardId { get; private set; }
    public bool HasCard => !string.IsNullOrEmpty(CardId);
    public string CardLabel => $"↗ {CardId}";

    public void RenumberCard(CardRenumbered r, string message)
    {
        if (!string.Equals(CardId, r.From, StringComparison.OrdinalIgnoreCase)) return;
        CardId = r.To;
        if (Name.StartsWith(r.From, StringComparison.OrdinalIgnoreCase)) Name = r.To + Name[r.From.Length..];
        OnPropertyChanged(nameof(CardId));
        OnPropertyChanged(nameof(CardLabel));
        Items.Add(new NoteItem($"{r.Text}, so its card is {r.To} now.", false));
        if (RunningHere) Say(message, message);
        else Save();
    }
    public Func<string, bool>? OpenCard { get; set; }
    [RelayCommand]
    void ShowCard()
    {
        if (CardId is not { } id) return;
        if (OpenCard?.Invoke(id) != true) Activity = $"{id} isn't on the board shown now.";
    }
    public string? Purpose { get; init; }
    public event Action<string, string>? Notify;
    public event Action? AsksSettled;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(InFlow))] public partial FlowRun? Flow { get; set; }
    public bool InFlow => Flow is not null;
    public event Action<bool>? TurnEnded;
    [ObservableProperty] public partial string Name { get; set; }
    public string Cwd { get; }
    public string? SessionId { get; private set => SetProperty(ref field, value); }
    public string? StoreFolder { get; set; }
    public Func<AgentViewModel, string>? StoreOf { get; set; }
    public Func<List<string>>? FreshArgs { get; set; }
    public string? Project { get; set; }
    public string? Plan { get; set; }
    public string? ProjectId { get; set; }
    public Func<string, string?>? QueueOf { get; set; }

    void NoteTokens(TurnFinished f)
    {
        if (f.Used.Count == 0) return;
        TokenLedger.Shared.Add(new TokenEntry
        {
            At = Services.Clock.GetLocalNow(), Project = ProjectId ?? Project ?? "", ProjectName = ProjectName, Agent = Id, AgentName = Name,
            Kind = Purpose ?? (Wrap is not null ? "fettle" : AgentPurposes.Chat), Card = CardId,
            Queue = CardId is { } card ? QueueOf?.Invoke(card) : null, Models = [.. f.Used],
        });
    }
    IReadOnlyList<ModelTokens>? _resumeTokens;
    Task _ending = Task.CompletedTask;
    readonly List<string> _args;
    DateTime _created;
    public DateTime Created => _created;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateLine), nameof(IsQuiet), nameof(Working), nameof(NeedsYou), nameof(Open), nameof(IsDone), nameof(IsFailed), nameof(IsPending), nameof(InBackground))]
    public partial AgentState State { get; set; }
    public bool IsPending => State == AgentState.Pending;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText))] public partial int PendingPlace { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText))] public partial bool Resting { get; set; }

    partial void OnStateChanged(AgentState value) => ArmIdle();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(IsDone), nameof(InBackground))]
    public partial IReadOnlyList<string> Background { get; set; } = [];

    public bool InBackground => State == AgentState.Idle && Background.Count > 0;

    partial void OnBackgroundChanged(IReadOnlyList<string> value) => ArmIdle();

    IUiTimer? _idleTimer;

    void ArmIdle()
    {
        _idleFrom = Services.Clock.GetUtcNow().UtcDateTime;
        StartIdleTimer(IdleClose.Limit);
    }

    DateTime _idleFrom;

    public void IdleLimitChanged()
    {
        var limit = IdleClose.Limit;
        var left = limit - (Services.Clock.GetUtcNow().UtcDateTime - _idleFrom);
        StartIdleTimer(limit <= TimeSpan.Zero ? limit : left < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : left);
    }

    void StartIdleTimer(TimeSpan limit)
    {
        _idleTimer?.Stop();
        if (State != AgentState.Idle || _session is null || limit <= TimeSpan.Zero || Background.Count > 0) return;
        _idleTimer ??= Services.Timers.Create(TimeSpan.FromMinutes(1), IdleTick);
        _idleTimer.Interval = limit;
        _idleTimer.Start();
    }

    void IdleTick()
    {
        _idleTimer?.Stop();
        if (State != AgentState.Idle || _session is null || LimitHit || ContinueAt is not null
            || Items.OfType<IPending>().Any(p => p.Pending) || Background.Count > 0) return;
        if (Compose.Length > 0) { ArmIdle(); return; }
        if (CloseSession("Darg (idle)")) Resting = true;
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(IsDone), nameof(IsFailed))] public partial bool TurnFailed { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateLine))] public partial int Steps { get; set; }
    [ObservableProperty] public partial string Activity { get; set; } = "";
    [ObservableProperty] public partial bool Unseen { get; set; }
    [ObservableProperty] public partial string Compose { get; set; } = "";
    [ObservableProperty] public partial string Model { get; set; } = "";

    [ObservableProperty] public partial IReadOnlyList<AgentChoice> ModelChoices { get; set; } = AgentChoices.Models;
    public IReadOnlyList<AgentChoice> EffortChoices => AgentChoices.Efforts;
    public IReadOnlyList<AgentChoice> ModeChoices => AgentChoices.Modes;
    [ObservableProperty] public partial AgentChoice ModelChoice { get; set; } = AgentChoices.Models[0];
    [ObservableProperty] public partial AgentChoice EffortChoice { get; set; } = AgentChoices.Efforts[0];
    [ObservableProperty] public partial AgentChoice ModeChoice { get; set; } = AgentChoices.Modes[0];
    string? _model, _effort, _mode;
    bool _fromSession;

    partial void OnModelChoiceChanged(AgentChoice value)
    {
        if (Picked(ref _model, value, s => s.SetModel(value.Value))) { _modelByHand = true; _runModel = _model; }
    }
    partial void OnEffortChoiceChanged(AgentChoice value)
    {
        if (Picked(ref _effort, value, s => s.SetEffort(value.Value))) { _effortByHand = true; _runEffort = _effort; }
    }
    partial void OnModeChoiceChanged(AgentChoice value) => Picked(ref _mode, value, s => s.SetPermissionMode(value.Value));

    bool Picked(ref string? field, AgentChoice? value, Action<AgentSession> tell)
    {
        if (_fromSession || value is null) return false;
        field = value.Value == AgentChoices.Default ? null : value.Value;
        _handPicked = true;
        if (_session is not null) tell(_session);
        Save();
        return true;
    }

    bool _modelByHand, _effortByHand;
    string? _runModel, _runEffort, _defaultModel;

    (string? Model, string? Effort) Running() => TokenSaver.Running(_model, _effort, _defaultModel, _modelByHand, _effortByHand);

    public void ApplyTokenSaver()
    {
        if (_session is not { } session) return;
        var (model, effort) = Running();
        if (model == _runModel && effort == _runEffort) return;
        if (model != _runModel) session.SetModel(model ?? AgentChoices.Default);
        if (effort != _runEffort) session.SetEffort(effort ?? AgentChoices.Default);
        _runModel = model;
        _runEffort = effort;
        Items.Add(new NoteItem(TokenSaver.On
            ? $"Optimise tokens on: {TokenSaver.Describe(model, effort)} from the next turn (it was given {TokenSaver.Describe(_model, _effort)})"
            : $"Optimise tokens off: back to {TokenSaver.Describe(model, effort)} from the next turn", false));
    }

    void NameDefaultModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return;
        _defaultModel = model;
        var keep = ModelChoice;
        _fromSession = true;
        ModelChoices = AgentChoices.ModelsWithDefault(model);
        ModelChoice = keep is null || keep.Value == AgentChoices.Default ? ModelChoices[0] : AgentChoices.Find(ModelChoices, keep.Value);
        _fromSession = false;
    }

    void NameDefaultModelSoon(string cwd)
    {
        if (AgentChoices.TryDefaultModelKept(cwd, Services.Environment, out var kept)) { NameDefaultModel(kept); return; }
        Task.Run(() => AgentChoices.DefaultModelKept(cwd, environment: Services.Environment)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } model) Services.Ui.Post(() => { if (_defaultModel is null) NameDefaultModel(model); });
        }, TaskScheduler.Default);
    }

    void ShowMode(string mode)
    {
        _fromSession = true;
        ModeChoice = AgentChoices.Find(AgentChoices.Modes, mode);
        _fromSession = false;
    }

    [ObservableProperty] public partial string Billing { get; set; } = "";
    bool OnSubscription { get; set; } = true;
    public bool Working => State is AgentState.Working or AgentState.Starting;
    public bool NeedsYou => State == AgentState.NeedsYou;
    public bool Open => _session is not null;
    public bool IsDone => State == AgentState.Idle && !TurnFailed && Background.Count == 0;
    public bool IsLiveOnCard => State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending || ((LimitHit || ContinueAt is not null) && State is AgentState.Idle or AgentState.Saved)
        || InBackground
        || RunningElsewhere || _foreignPending is not null;
    public LeavingAgent? Leaving()
    {
        if (Gone || RunningElsewhere || OnOtherMachine && State == AgentState.Saved) return null;
        LeavingAgentState? state = State switch
        {
            AgentState.Starting or AgentState.Working => LeavingAgentState.Working,
            AgentState.NeedsYou => LeavingAgentState.NeedsYou,
            AgentState.Pending => LeavingAgentState.Waiting,
            AgentState.Idle or AgentState.Saved when ContinueAt is not null => LeavingAgentState.CarryOn,
            AgentState.Idle when Background.Count > 0 => LeavingAgentState.Background,
            _ => null,
        };
        return state is { } s ? new LeavingAgent(Id, Name, s, CardId, Cwd) : null;
    }
    public bool IsFailed => (State == AgentState.Idle && TurnFailed) || State == AgentState.Exited;
    public string StateText => State switch
    {
        AgentState.Starting => "starting",
        AgentState.Working => Steps switch { 0 => "working", 1 => "working · 1 step", _ => $"working · {Steps} steps" },
        AgentState.NeedsYou => "needs you",
        AgentState.Pending => AgentCap.State(PendingPlace),
        AgentState.Saved when RunningOn is { } on => on,
        AgentState.Saved when _foreignPending is not null => $"waiting to start on {OtherMachine}",
        AgentState.Idle or AgentState.Saved when ContinueAt is { } at => $"out of usage · carries on {When(at, Services.Clock.GetLocalNow().Date)}" + (OtherMachine is { } there ? $" on {there}" : ""),
        AgentState.Idle when LimitHit => "out of usage",
        AgentState.Idle when Background.Count > 0 => Background.Count == 1 ? $"waiting on {Background[0]}" : $"waiting on {Background.Count} background tasks",
        AgentState.Idle => TurnFailed ? "stopped with an error" : "done",
        AgentState.Saved when CardDone && FinishedTurn => "Complete, pending removal",
        AgentState.Saved when Resting => "resting · send to carry on",
        AgentState.Saved => "saved · send to carry on", _ => "ended",
    };

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText))] public partial bool CardDone { get; set; }

    public bool FinishedTurn =>
        Items.LastOrDefault(i => !(i is NoteItem { Bad: false } c && ClosedAfterTurn(c.Text))) is NoteItem { Bad: false } n
        && n.Text.StartsWith("Turn done", StringComparison.Ordinal);

    public bool EndedInError => State switch
    {
        AgentState.Exited => true,
        AgentState.Idle => TurnFailed,
        AgentState.Saved => TurnFailed || SavedInError(),
        _ => false,
    };

    bool SavedInError()
    {
        var i = Items.Count - 1;
        while (i >= 0 && Items[i] is NoteItem { Bad: false } c && ClosedAfterTurn(c.Text)) i--;
        if (i >= 0 && Items[i] is NoteItem { Bad: false } n && n.Text.StartsWith("Turn done", StringComparison.Ordinal)) i--;
        return i >= 0 && Items[i] is NoteItem { Bad: true };
    }

    const string ClosedTail = ". Send a message to carry on.";

    static bool ClosedAfterTurn(string note) =>
        note.StartsWith("Session closed", StringComparison.Ordinal) && note.EndsWith(ClosedTail, StringComparison.Ordinal)
        && !note.EndsWith(" mid-turn" + ClosedTail, StringComparison.Ordinal);

    public static TimeSpan QuietAfter { get; set; } = TimeSpan.FromSeconds(45);
    string _phase = "";
    DateTime _phaseSince, _lastOutput;
    public TimeProvider Clock { get; set; } = TimeProvider.System;
    DateTime Now => Clock.GetUtcNow().UtcDateTime;

    void SetPhase(string phase)
    {
        _phase = phase;
        _phaseSince = _lastOutput = Now;
        PhaseClock.Start(this);
        RefreshPhase();
    }

    internal bool PhaseTick()
    {
        if (State is not (AgentState.Starting or AgentState.Working)) { ClearPhase(); return false; }
        RefreshPhase();
        return true;
    }

    bool _stallTold;

    internal void StallTick() => Services.Ui.Post(CheckStall);

    void CheckStall()
    {
        if (_stallTold || _phase.Length == 0 || Now - _lastOutput < StallLimits.Floor) return;
        if (Background.Count > 0 || LimitHit || ContinueAt is not null || Items.OfType<IPending>().Any(p => p.Pending)) return;
        var kind = Purpose ?? (Wrap is not null ? "fettle" : AgentPurposes.Chat);
        if (Services.Stalls.For(kind) is not { } limit) return;
        var quiet = Now - _lastOutput;
        if (quiet < limit.Limit) return;
        _stallTold = true;
        var card = HasCard && CardId is { } id ? $"{id} · " : "";
        Notify?.Invoke(NotificationEntry.Stalled, $"{card}nothing for {StallLimits.Span(quiet)}: {limit.Reason}. It is still running.");
    }

    void ClearPhase()
    {
        _phase = "";
        PhaseClock.Stop(this);
        RefreshPhase();
    }

    void RefreshPhase() { OnPropertyChanged(nameof(StateLine)); OnPropertyChanged(nameof(IsQuiet)); }

    public bool IsQuiet => _phase.Length > 0 && State is AgentState.Starting or AgentState.Working && Now - _lastOutput >= QuietAfter;

    public string StateLine
    {
        get
        {
            if (_phase.Length == 0 || State is not (AgentState.Starting or AgentState.Working)) return StateText;
            var now = Now;
            var line = $"{_phase} {(int)(now - _phaseSince).TotalSeconds} s" + (Steps > 0 ? $" · {Steps} steps" : "");
            return IsQuiet ? $"{line} · no reply for {(int)(now - _lastOutput).TotalSeconds} s" : line;
        }
    }

    void TurnBegins(string what)
    {
        MarkTurnStarted();
        Steps = 0;
        TurnFailed = false;
        Activity = what;
        _continuing = _carryingOn;
        _carryingOn = false;
        _rejected = null;
        StopWaiting();
        LimitHit = false;
        Save();
    }


    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(CanContinueAfterReset))] public partial bool LimitHit { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(WaitingForReset), nameof(CanContinueAfterReset), nameof(LimitLine))]
    public partial DateTimeOffset? ContinueAt { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LimitLine))] public partial DateTimeOffset? LimitResets { get; set; }
    public bool WaitingForReset => ContinueAt is not null;
    public bool CanContinueAfterReset => LimitHit && ContinueAt is null;
    public string LimitLine => ContinueAt is { } at ? $"Out of usage. Carries on by itself {When(at, Services.Clock.GetLocalNow().Date)}."
        : LimitResets is { } r ? $"Out of usage until {When(r, Services.Clock.GetLocalNow().Date)}." : "Out of usage; Claude didn't say when it resets.";
    public const string CarryOnMessage = "Your usage limit has reset. Carry on with what you were doing where you left off.";

    public const string CutOffMessage = "Darg closed while you were mid-turn (a crash, a close or an update), so your last turn was cut off. "
        + "Carry on with what you were doing where you left off: check what you had already done before going on.";
    public const string CutOffNote = "Cut off mid-turn when Darg last closed: resuming its session to carry on.";

    public static TimeSpan ResetTick { get; set; } = TimeSpan.FromSeconds(20);
    public Func<bool>? AutoContinue { get; set; }

    UsageLimited? _rejected;
    bool _carryingOn, _continuing;
    IUiTimer? _waitTimer;

    [RelayCommand]
    public void ContinueAfterReset()
    {
        if (CanContinueAfterReset) WaitFor(UsageLimit.ContinueAt(LimitResets, null, Services.Clock.GetLocalNow()));
    }

    [RelayCommand]
    void CancelContinue()
    {
        StopWaiting();
        Items.Add(new NoteItem("Won't carry on by itself. Send a message when you want it to.", false));
        Activity = LimitLine;
        Save();
    }

    void WaitFor(DateTimeOffset at)
    {
        ContinueAt = at;
        Activity = LimitLine;
        _waitTimer ??= Services.Timers.Create(ResetTick, CheckWait);
        _waitTimer.Start();
        Save();
    }

    void StopWaiting()
    {
        _waitTimer?.Stop();
        ContinueAt = null;
    }

    void CheckWait()
    {
        if (ContinueAt is not { } at || Services.Clock.GetLocalNow() < at) return;
        if (OnOtherMachine) { _waitTimer?.Stop(); return; }
        StopWaiting();
        if (Working || NeedsYou) return;
        _carryingOn = true;
        if (WaitInLine is not { } line) Say("↻ Carry on (the usage limit has reset)", CarryOnMessage);
        else if (SayWhenFree("↻ Carry on (the usage limit has reset)", CarryOnMessage)) line(this);
    }

    public Action<AgentViewModel>? WaitInLine { get; set; }

    public static string When(DateTimeOffset t, DateTime today)
    {
        var local = t.ToLocalTime().DateTime;
        var clock = local.ToString(local.Minute == 0 ? "htt" : "h:mmtt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
        var days = (local.Date - today).Days;
        return days switch { 0 => $"at {clock}", 1 => $"tomorrow {clock}", _ => $"{local:ddd d MMM} {clock}" };
    }

    public AgentViewModel(DesktopSeams services, IFileStore fileStore, string cwd, string prompt, string? cardId = null, string? name = null, IEnumerable<string>? args = null, string? shown = null, string? id = null,
        ProfilePicking? profile = null, Func<IReadOnlyList<string>>? mcp = null, Func<string, AgentSession?>? spare = null,
        bool pending = false, Task<IReadOnlyList<string>?>? prepared = null, Func<IEnumerable<string>>? argsLater = null, IAgentLauncher? launcher = null)
    {
        Services = services; _created = Services.Clock.GetLocalNow().DateTime;
        Stages = new StartStages(Services.Clock);
        FileStore = fileStore;
        Launcher = launcher;
        if (id is not null) Id = id;
        _args = args?.ToList() ?? [];
        using (StallWatch.Shared.Section("Agent.Prepare"))
            _prepared = PrepareLaunch(services, cwd, prepared, mcp, argsLater, [.. _args], spare is not null, noHooks: false);
        _ = _prepared.ContinueWith(_ => Stages.Mark(StartStages.Prepared), TaskScheduler.Default);
        if (pending) { _slot = new(TaskCreationOptions.RunContinuationsAsynchronously); PendingMessage = prompt; State = AgentState.Pending; Stages.Wait("Waiting to start."); }
        McpArgs = mcp;
        _takeSpare = spare;
        _firstClock = new AgentTimings(Id, logFile: services.AgentsLog, files: services.Files);
        Cwd = cwd;
        CardId = cardId;
        using (StallWatch.Shared.Section("Agent.Model"))
        {
            NameDefaultModelSoon(cwd);
            _mode = AgentChoices.NewAgentMode;
            ShowMode(_mode);
        }
        var visible = shown ?? prompt;
        Name = name ?? (visible.Length > 40 ? visible[..40].TrimEnd() + "…" : visible);
        using (StallWatch.Shared.Section("Agent.FirstItem")) Items.Add(new UserItem(visible, FileStore));
        using var starting = StallWatch.Shared.Section("Agent.Starting");
        if (profile is null && _slot is null) Begin(prompt, resume: false);
        else _ = StartOnProfile(profile ?? ProfilePicking.Of(Task.FromResult<ProfilePick?>(null)), prompt);
    }


    TaskCompletionSource? _slot;
    public string? PendingMessage { get; private set; }

    public StartStages Stages { get; }
    public string StartText => Stages.Text();

    public void Go()
    {
        if (_slot is not { } slot) return;
        _slot = null;
        Stages.Release();
        PendingPlace = 0;
        if (State == AgentState.Pending) { State = AgentState.Starting; Activity = "Starting…"; SetPhase("starting Claude"); }
        slot.TrySetResult();
        if (_heldResume is { } held) { _heldResume = null; Resume(held); }
    }

    [RelayCommand]
    void StartNow() => Go();

    async Task<bool> WaitForSlot(string message)
    {
        if (_slot is not { } slot) return !_ended;
        PendingMessage = message;
        State = AgentState.Pending;
        Save();
        await slot.Task;
        PendingMessage = null;
        return !_ended;
    }

    async Task WaitAgain(string message)
    {
        if (!await WaitForSlot(message)) return;
        Begin(message, resume: false);
        Save();
    }

    [ObservableProperty] public partial string Profile { get; set; } = "";
    public bool NoHooks { get; private set; }
    public bool NoMcp { get; private set; }
    bool _handPicked, _ended;
    Func<string, AgentSession?>? _takeSpare;
    AgentTimings? _firstClock;

    async Task StartOnProfile(ProfilePicking picking, string prompt)
    {
        ProfilePick? pick = null;
        var clock = _firstClock;
        clock?.PickStarted();
        AgentSession? early = null;
        var earlyNoHooks = false;
        var earlyNoMcp = false;
        if (_slot is not null) State = AgentState.Pending;
        else if (!picking.Result.IsCompleted)
        {
            _whilePicking = [];
            State = AgentState.Starting;
            Activity = "Picking a model…"; SetPhase("picking a model");
            HaikuWait? wait = null;
            try { wait = await picking.Waiting; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            if (wait is not null && !_ended && !_shut && !picking.Result.IsCompleted) await Prepared();
            if (wait is not null && !_ended && !_shut && !picking.Result.IsCompleted)
            {
                NoHooks = earlyNoHooks = wait.NoHooks;
                NoMcp = earlyNoMcp = wait.NoMcp;
                Begin(null, resume: false);
                early = _session;
                if (early is null) { _whilePicking = null; return; }
                Activity = "Picking a model…";
            }
        }
        try { pick = await picking.Result; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
        clock?.PickEnded(pick?.Profile.Name, pick?.Why);
        var held = _whilePicking ?? [];
        _whilePicking = null;
        if (_ended) return;
        NoHooks = pick is not null && !pick.Profile.Hooks;
        NoMcp = pick is not null && !pick.Profile.Mcp;
        if (pick is not null && !_handPicked)
        {
            _model = pick.Profile.Model == AgentChoices.Default ? null : pick.Profile.Model;
            _effort = pick.Profile.Effort == AgentChoices.Default ? null : pick.Profile.Effort;
            _fromSession = true;
            ModelChoice = AgentChoices.Find(AgentChoices.Models, _model);
            EffortChoice = AgentChoices.Find(AgentChoices.Efforts, _effort);
            _fromSession = false;
            Profile = pick.Profile.Name;
            Items.Add(new NoteItem($"Profile {pick.Profile.Name} ({pick.Profile.Summary}) · {pick.Why}", false));
        }
        if (early is not null && _session == early && (NoHooks != earlyNoHooks || NoMcp != earlyNoMcp))
        {
            _session = null;
            _ = early.DisposeAsync().AsTask();
            Items.Add(new NoteItem(NoHooks != earlyNoHooks
                ? (NoHooks ? "Started again without hooks, as its profile says." : "Started again with hooks, as its profile says.")
                : (NoMcp ? "Started again without MCP servers, as its profile says." : "Started again with its project's MCP servers, as its profile says."), false));
            _firstClock = clock;
            BeginWith(prompt, held);
        }
        else if (early is null)
        {
            if (!await WaitForSlot(prompt)) return;
            await Prepared();
            if (_ended) return;
            BeginWith(prompt, held);
        }
        else if (_session is { } session) SendHeld(session, [prompt, .. held]);
        else if (!_shut)
        {
            if (!Items.OfType<NoteItem>().Any(n => n.Bad))
                Items.Add(new NoteItem("Claude ended while its model was being picked, so nothing was sent. Start a new agent.", true));
            Activity = "Claude ended while its model was being picked.";
            State = AgentState.Exited;
        }
        Save();
    }

    Task<Launch>? _prepared;

    internal sealed record Launch(IReadOnlyList<string> Mcp, List<string>? Args, bool FolderHere, IReadOnlyDictionary<string, string>? Texts, string? DefaultModel = null);

    static Task<Launch> PrepareLaunch(DesktopSeams services, string cwd, Task<IReadOnlyList<string>?>? ready, Func<IReadOnlyList<string>>? mcp,
        Func<IEnumerable<string>>? args, List<string> argsNow, bool spare, bool noHooks) =>
        Task.Run(async () =>
        {
            IReadOnlyList<string>? flags = null;
            if (ready is not null) try { flags = await ready.ConfigureAwait(false); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            if (flags is null && mcp is not null) try { flags = mcp(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            flags ??= McpServers.LaunchArgs(null, services.InstanceFolder, McpServers.Sources.Here(services.Environment, services.Files, services.Clock, ArtifactHost.Server?.McpUrl));
            List<string>? made = null;
            if (args is not null) try { made = args().ToList(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            IReadOnlyList<string> hooks = noHooks || spare ? ModelProfiles.NoHooksArgs(services.Files, services.Clock) : [];
            var texts = spare ? SpareSession.FileTexts(services.Files, [.. made ?? argsNow, .. flags, .. hooks]) : null;
            bool here;
            try { here = services.Files.DirectoryExists(cwd); } catch (Exception) { here = false; }
            string? model = null;
            try { model = AgentChoices.DefaultModelKept(cwd, services.Environment); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
            return new Launch(flags, made, here, texts, model);
        });

    async Task Prepared()
    {
        if (_prepared is not { IsCompleted: false } p) return;
        if (State != AgentState.Pending) { State = AgentState.Starting; Activity = "Starting…"; SetPhase("starting Claude"); }
        try { await p; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
    }

    void BeginWith(string prompt, List<string> held)
    {
        Begin(prompt, resume: false);
        SendAfter(held);
    }

    void SendAfter(List<string> held)
    {
        if (_session is { } session) foreach (var m in held) Deliver(session, m);
        else _bringingIn?.AddRange(held);
    }

    void SendHeld(AgentSession session, IReadOnlyList<string> messages)
    {
        var (model, effort) = Running();
        if (model != _runModel) session.SetModel(model ?? AgentChoices.Default);
        if (effort != _runEffort) session.SetEffort(effort ?? AgentChoices.Default);
        (_runModel, _runEffort) = (model, effort);
        NoteTokenSaver(model, effort);
        foreach (var m in messages) Deliver(session, m);
        TurnBegins("Starting…");
        State = AgentState.Starting;
    }

    List<string>? _whilePicking;

    void NoteTokenSaver(string? runModel, string? runEffort)
    {
        if (runModel != _model || runEffort != _effort)
            Items.Add(new NoteItem($"Optimise tokens is on: starting on {TokenSaver.Describe(runModel, runEffort)} (it was given {TokenSaver.Describe(_model, _effort)})", false));
    }

    public Func<IReadOnlyList<string>>? McpArgs { get; set; }
    public IAgentLauncher? Launcher { get; set; }

    public Func<string, string>? Wrap { get; set; }

    public void Say(string shown, string sent)
    {
        if (State == AgentState.Pending)
        {
            Items.Add(new NoteItem("It hasn't started yet: it is waiting for one of this project's agents to stop. Press Start now to start it, then send this.", true));
            return;
        }
        if (ClaimToSend() is { } busy)
        {
            Items.Add(new NoteItem($"Not sent: {char.ToLowerInvariant(busy[0])}{busy[1..]}. Send it once that turn ends, or Take over.", true));
            Activity = busy;
            return;
        }
        Items.Add(new UserItem(shown, FileStore));
        if (_whilePicking is not null && !_ended) { _whilePicking.Add(sent); return; }
        if (_bringingIn is not null) { _bringingIn.Add(sent); return; }
        if (_session is null) { Resume(sent); return; }
        Deliver(_session, sent);
        TurnBegins("Thinking…");
        State = AgentState.Working;
    }

    public bool SayWhenFree(string shown, string sent)
    {
        if (State != AgentState.Saved || _slot is not null || OtherMachine is not null || RunningOn is not null || SessionId is null)
        {
            Say(shown, sent);
            return false;
        }
        _slot = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Items.Add(new UserItem(shown, FileStore));
        _heldResume = sent;
        State = AgentState.Pending;
        return true;
    }

    string? _heldResume;

    bool _resuming;
    bool _started;
    int _history = -1;
    string? _resumeMessage;

    void Resume(string sent)
    {
        _history = Items.Count - 1;
        if (SessionId is null) { if (!FolderMissing()) StartFresh(ResumeFallback.NoSession, sent); return; }
        Items.Add(new NoteItem("Resuming the session…", false));
        Begin(sent, resume: true);
    }

    bool FolderMissing()
    {
        if (Services.Files.DirectoryExists(Cwd)) return false;
        var says = ResumeFallback.MissingFolder(Cwd);
        Items.Add(new NoteItem(says, true));
        Activity = OneLine(says);
        MarkTurnEnded();
        State = SessionId is not null ? AgentState.Saved : AgentState.Exited;
        Save();
        return true;
    }

    void StartFresh(string why, string message)
    {
        _resuming = false;
        var dead = _session;
        _session = null;
        Background = [];
        if (dead is not null) _ = dead.DisposeAsync().AsTask();
        var history = Items.Take(Math.Clamp(_history, 0, Items.Count)).Select(ToRecord).OfType<ItemRecord>().ToList();
        var since = Items.Skip(Math.Clamp(_history + 1, 0, Items.Count)).OfType<UserItem>().Select(u => u.Text).ToList();
        if (since.Count > 0) message = string.Join("\n\n", [message, .. since]);
        var file = ResumeFallback.TranscriptFile(StoreFolder ?? Path.Combine(Path.GetTempPath(), "darg-transcripts"), Id);
        try
        {
            Services.Files.CreateDirectory(Path.GetDirectoryName(file)!);
            Services.Files.WriteAllText(file, ResumeFallback.Transcript(Name, Id, Cwd, CardId, SessionId, history, Services.Clock.GetLocalNow().DateTime));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Items.Add(new NoteItem($"Couldn't resume: {why}; and couldn't write its transcript to start fresh: {e.Message}", true));
            Activity = OneLine($"Couldn't resume: {why}");
            MarkTurnEnded();
            State = SessionId is not null ? AgentState.Saved : AgentState.Exited;
            Save();
            return;
        }
        Items.Add(new NoteItem(ResumeFallback.Note(why, file), false));
        var folder = Path.GetDirectoryName(file)!;
        if (!_args.Where((a, i) => i > 0 && _args[i - 1] == "--add-dir").Any(a => string.Equals(Path.GetFullPath(a), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)))
            _args.AddRange(["--add-dir", folder]);
        SessionId = null;
        Begin(ResumeFallback.Opening(file, why, history, message), resume: false);
        Save();
    }

    public AgentViewModel(DesktopSeams services, AgentRecord r, string storeFolder, IFileStore fileStore)
    {
        Services = services;
        Stages = new StartStages(Services.Clock);
        FileStore = fileStore;
        Id = r.Id; Name = r.Name; Cwd = r.Cwd; CardId = r.CardId; Purpose = r.Purpose; SessionId = r.SessionId; Project = r.Project; Plan = r.Plan;
        _args = r.Args; _created = r.Created; StoreFolder = storeFolder; SavedUpdated = r.Updated;
        _model = r.Model; _effort = r.Effort; _mode = r.Mode;
        _modelByHand = r.ModelByHand; _effortByHand = r.EffortByHand; NoHooks = r.NoHooks; NoMcp = r.NoMcp;
        NameDefaultModelSoon(Cwd);
        _fromSession = true;
        ModelChoice = AgentChoices.Find(ModelChoices, r.Model);
        EffortChoice = AgentChoices.Find(AgentChoices.Efforts, r.Effort);
        ModeChoice = AgentChoices.Find(AgentChoices.Modes, r.Mode);
        _fromSession = false;
        foreach (var i in r.Items) Items.Add(WithShell(FromRecord(i, fileStore)));
        Activity = OneLine(Items.OfType<TextItem>().LastOrDefault()?.Text);
        State = AgentState.Saved;
        _autoResumed = r.AutoResumed;
        var staleMark = LoadMark(r);
        var mine = !OnOtherMachine;
        if (r.Pending is { } first && SessionId is null)
        {
            if (!mine) { _foreignPending = first; Activity = $"Waiting to start on {OtherMachine}."; return; }
            _slot = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = WaitAgain(first);
            return;
        }
        if (r.ContinueAt is { } at) { LimitHit = true; if (mine) WaitFor(at); else ContinueAt = at; }
        else CutOff = mine && WasCutOff();
        if (staleMark) Save();
    }


    public bool CutOff { get; private set; }
    public bool LeftCutOff { get; private set; }
    public bool AutoResumed => _autoResumed;
    bool _autoResumed;

    bool WasCutOff() =>
        !OnOtherMachine && Purpose is AgentPurposes.Work or AgentPurposes.Rework && CardId is not null && SessionId is not null
        && CutMidTurn;

    public bool CutMidTurn => State == AgentState.Saved && Items.Count > 0 && !FinishedTurn && !EndedInError
        && !(Items[^1] is NoteItem { Bad: false } n && n.Text.StartsWith("Session closed", StringComparison.Ordinal));

    public bool StoppedOnLimit => LimitHit
        || State is AgentState.Saved or AgentState.Idle
        && Items.LastOrDefault(i => !(i is NoteItem { Bad: false } c && ClosedAfterTurn(c.Text))) switch
        {
            NoteItem { Bad: true } n => UsageLimit.IsLimit(n.Text),
            TextItem t => UsageLimit.IsLimit(t.Text),
            _ => false,
        };

    public bool CutShort => !IsLiveOnCard && !CutOff && !Gone
        && (StoppedOnLimit || LeftCutOff || CutMidTurn || Purpose == AgentPurposes.Flow && Flow is null);

    public bool SeeToCutOff(bool stillWorked)
    {
        if (!CutOff) return false;
        CutOff = false;
        if (!stillWorked) return false;
        if (_autoResumed)
        {
            LeftCutOff = true;
            if (!(Items.LastOrDefault() is NoteItem { Text: CutOffAgainNote }))
                Items.Add(new NoteItem(CutOffAgainNote, false));
            Activity = CutOffAgainNote;
            Save();
            return false;
        }
        Items.Add(new NoteItem(CutOffNote, false));
        _autoResumed = true;
        Say("↻ Carry on (Darg closed mid-turn)", CutOffMessage);
        Save();
        return true;
    }

    public const string CutOffAgainNote = "Cut off mid-turn again on the turn Darg resumed it for: not resumed a second time. Send a message to carry on.";

    public void Shut()
    {
        _shut = true;
        End();
        PhaseClock.Stop(this);
    }
    bool _shut;

    void Begin(string? message, bool resume)
    {
        if (_shut) { Items.Add(new NoteItem("Not started: its project has closed.", false)); return; }
        if (resume && !_broughtIn && SessionId is { } sid && StoreFolder is { } store && (CardBranchOf is not null || Services.Files.DirectoryExists(Cwd)))
        { BringIn(message, sid, store); return; }
        if (_prepared is not { IsCompleted: true } prepared)
        {
            _prepared ??= PrepareLaunch(Services, Cwd, null, McpArgs, resume && SessionId is not null ? FreshArgs : null, [.. _args],
                spare: !resume && _takeSpare is not null, noHooks: NoHooks);
            AwaitLaunch(message, resume);
            return;
        }
        _prepared = null;
        var launch = prepared.IsCompletedSuccessfully ? prepared.Result : new Launch(McpServers.LaunchArgs(null, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment, Services.Files, Services.Clock, ArtifactHost.Server?.McpUrl)), null, true, null);
        _broughtIn = false;
        if (!launch.FolderHere && FolderMissing()) return;
        Resting = false;
        _resuming = resume && SessionId is not null;
        _resumeMessage = _resuming ? message : null;
        _started = false;
        LeftCutOff = false;
        using var timing = StallWatch.Shared.Section("Agent.Begin");
        try
        {
            if (launch.Args is { } fresh) { _args.Clear(); _args.AddRange(fresh); }
            if (_defaultModel is null && launch.DefaultModel is { } named) NameDefaultModel(named);
            List<string> args = resume && SessionId is not null ? ["--resume", SessionId, .. _args] : [.. _args];
            var (runModel, runEffort) = Running();
            args.AddRange(AgentChoices.LaunchArgs(runModel, runEffort, _mode));
            args.AddRange(NoMcp ? ModelProfiles.NoMcpArgs : launch.Mcp);
            if (NoHooks) args.AddRange(ModelProfiles.NoHooksArgs(Services.Files, Services.Clock));
            if (message is not null) NoteTokenSaver(runModel, runEffort);
            AgentSession session;
            var clock = _firstClock ?? new AgentTimings(Id, logFile: Services.AgentsLog, files: Services.Files);
            _firstClock = null;
            var take = resume ? null : _takeSpare;
            _takeSpare = null;
            if (take is not null && take(SpareSession.KeyFor(Services.Files, Cwd, args, ArtifactHost.Server?.ApiUrl, launch.Texts)) is { } spare) { session = spare; session.Retime(clock); }
            else using (StallWatch.Shared.Section("AgentSession.Start")) session = AgentSession.Start(Cwd, extraArgs: args, apiUrl: ArtifactHost.Server?.ApiUrl, timings: clock, launcher: Launcher);
            _session = session;
            Stages.Mark(StartStages.Launched, resume ? "resume" : null);
            if (resume && SessionId is { } resumed) session.CarryTokens(_resumeTokens ?? SessionCarry.CarriedTokens(Services.Files, SessionCarry.Projects(Services.Environment), Cwd, resumed));
            _resumeTokens = null;
            (_runModel, _runEffort) = (runModel, runEffort);
            var inbox = new StreamInbox(a => Services.Ui.Post(a), events =>
            {
                foreach (var (e, read) in events)
                {
                    if (_session != session) return;
                    On(e);
                    clock.Shown(e, System.Diagnostics.Stopwatch.GetElapsedTime(read));
                }
            });
            inbox.Pace = () => StreamInbox.PaceFor(Volatile.Read(ref _streamedLength));
            session.Event += inbox.Add;
            if (message is not null)
            {
                Deliver(session, message);
                TurnBegins("Starting…");
            }
            State = AgentState.Starting;
        }
        catch (Exception e)
        {
            Items.Add(new NoteItem($"Couldn't start Claude: {e.Message}", true));
            Activity = OneLine($"Couldn't start Claude: {e.Message}");
            State = AgentState.Exited;
        }
    }

    void AwaitLaunch(string? message, bool resume)
    {
        var held = _bringingIn = [];
        State = AgentState.Starting;
        if (message is not null) { Activity = "Starting…"; SetPhase("starting Claude"); }
        _prepared!.ContinueWith(_ => Services.Ui.Post(() =>
        {
            if (_bringingIn != held) return;
            _bringingIn = null;
            Begin(message, resume);
            SendAfter(held);
        }), TaskScheduler.Default);
    }


    List<string>? _bringingIn;
    bool _broughtIn;

    void BringIn(string? message, string sessionId, string store)
    {
        var held = _bringingIn = [];
        State = AgentState.Starting;
        var cwd = Cwd;
        var folder = AgentStore.AgentFolder(store, Id);
        var branchOf = CardBranchOf;
        var ending = _ending;
        SessionCarry.BringLater(Services.Files, SessionCarry.Projects(Services.Environment), cwd, sessionId, folder).ContinueWith(t =>
        {
            try { ending.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
            var carried = SessionCarry.CarriedTokens(Services.Files, SessionCarry.Projects(Services.Environment), cwd, sessionId);
            var branch = BranchLater(() => branchOf?.Invoke() is { } at ? [CardTravel.Bring(at, Services.Files)] : []).Result;
            Services.Ui.Post(() =>
            {
                if (_bringingIn != held) return;
                _bringingIn = null;
                var outcome = t.IsCompletedSuccessfully ? t.Result : SessionCarry.Outcome.Failed;
                if (outcome is SessionCarry.Outcome.Copied) Items.Add(new NoteItem("Brought its conversation in from its saved copy.", false));
                else if (outcome is SessionCarry.Outcome.Failed) Items.Add(new NoteItem("Couldn't bring its saved conversation in; resuming with what Claude has here.", true));
                foreach (var b in branch) if (b.Note.Length > 0) Items.Add(new NoteItem(b.Note, !b.Done));
                _broughtIn = true;
                _resumeTokens = carried;
                Begin(message, resume: true);
                SendAfter(held);
            });
        }, TaskScheduler.Default);
    }


    public Func<CardBranchAt?>? CardBranchOf { get; set; }
    Task _branchWork = Task.CompletedTask;
    readonly object _branchLock = new();
    string? _lastBranchNote;
    string? _branchSeen;

    Task<List<CardTravel.Result>> BranchLater(Func<List<CardTravel.Result>> work)
    {
        lock (_branchLock)
        {
            var next = _branchWork.ContinueWith(_ =>
            {
                try { return work(); }
                catch (Exception e) { return [new CardTravel.Result(false, $"Couldn't see to its card branch: {e.Message}")]; }
            }, TaskScheduler.Default);
            _branchWork = next;
            return next;
        }
    }

    void CarryBranch()
    {
        if (CardBranchOf is not { } of || StoreFolder is null) return;
        BranchLater(() =>
            {
                if (of() is not { } at) return [];
                var lines = CardTravel.AfterTurn(at, _branchSeen, out var seen);
                _branchSeen = seen;
                return lines.Select(l => new CardTravel.Result(l.StartsWith("Pushed ", StringComparison.Ordinal), l)).ToList();
            })
            .ContinueWith(t => Services.Ui.Post(() =>
            {
                if (Gone) return;
                var said = false;
                foreach (var r in t.Result)
                {
                    if (r.Note == _lastBranchNote) continue;
                    Items.Add(new NoteItem(r.Note, r.Note.StartsWith("Couldn't", StringComparison.Ordinal)));
                    _lastBranchNote = r.Note;
                    said = true;
                }
                if (said) Save();
            }), TaskScheduler.Default);
    }

    void KeepConversation()
    {
        if (StoreFolder is not { } store || SessionId is not { } sid || Gone) return;
        SessionCarry.KeepLater(Services.Files, SessionCarry.Projects(Services.Environment), Cwd, sid, AgentStore.AgentFolder(store, Id), () => !Gone);
    }

    public bool Gone { get; set; }


    public bool LiveHere => _session is not null || State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending
        || ContinueAt is not null && !OnOtherMachine || Flow is not null;
    public DateTime SavedUpdated { get; private set; }
    public DateTime SaveAskedAt { get; private set; }
    public ListedAgent Listed() => new(Id, LiveHere, SavedUpdated, SaveAskedAt);

    public void ArrivedFromDisk() => CutOff = false;

    public void Save()
    {
        if (StoreFolder is null || Gone) return;
        using var timing = StallWatch.Shared.Section("Agent.Save");
        SaveAskedAt = Services.Clock.GetLocalNow().DateTime;
        try
        {
            if (StoreOf?.Invoke(this) is { } now && !string.Equals(Path.GetFullPath(now).TrimEnd('\\', '/'), Path.GetFullPath(StoreFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                var was = StoreFolder;
                StoreFolder = now;
                var (from, to) = (AgentStore.AgentFolder(was, Id), AgentStore.AgentFolder(now, Id));
                AgentPictures.Move(FileStore, from, to);
                foreach (var tool in Items.OfType<ToolItem>()) tool.Rebase(from, to);
                AgentStore.Delete(was, Id, Services.StoreProbe, Services.Files);
            }
            SavedUpdated = SaveAskedAt;
            _machine ??= _here;
            AgentStore.SaveLater(StoreFolder, Record(Items.Select(ToRecord).OfType<ItemRecord>().ToList()), probe: Services.StoreProbe, files: Services.Files);
        }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}");  }
    }

    AgentRecord Record(List<ItemRecord> items) => new()
    {
        Id = Id, Name = Name, Cwd = Cwd, CardId = CardId, Purpose = Purpose, Project = Project, Plan = Plan, SessionId = SessionId, Args = [.. _args],
        Model = _model, Effort = _effort, Mode = _mode, ModelByHand = _modelByHand, EffortByHand = _effortByHand, ContinueAt = ContinueAt, AutoResumed = _autoResumed,
        NoHooks = NoHooks, NoMcp = NoMcp, Pending = PendingMessage ?? _foreignPending, Machine = _machine, TurnStarted = _turnStarted,
        Created = _created, Updated = SavedUpdated, Items = items,
    };

    public bool RunningHere => !Gone && !RunningElsewhere && (State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou || InBackground);

    public RunningEntry AsRunning(string projectId, string projectName)
    {
        var first = Items.OfType<UserItem>().FirstOrDefault()?.Text;
        var record = Record(first is null ? [] : [new() { Kind = "user", Text = RunningAgents.Clip(first) }]);
        record.Pending = null;
        record.TurnStarted = null;
        return new()
        {
            Id = Id, Project = projectId, ProjectName = projectName, Name = Name, Card = CardId, Purpose = Purpose, Session = SessionId,
            Cwd = Cwd, Prompt = RunningAgents.Clip(first), Since = Services.Clock.GetLocalNow(), Record = record,
        };
    }

    static ItemRecord? ToRecord(TranscriptItem i) => i switch
    {
        UserItem u => new() { Kind = "user", Text = u.Text },
        TextItem { Partial: true } => null,
        TextItem t => new() { Kind = "text", Text = t.Text },
        NoteItem n => new() { Kind = "note", Text = n.Text, Bad = n.Bad },
        ToolItem t => ToolRecord(t),
        QuestionItem q => new() { Kind = "note", Text = "Asked: " + string.Join(" / ", q.Questions.Select(g => g.Question + (g.Chosen is null ? "" : $" → {g.Chosen}"))) },
        PermissionItem p => new() { Kind = "note", Text = $"Wanted {p.Tool}: {p.Decision ?? "no answer"}" },
        CardDecisionItem { Open: false } d => new() { Kind = "note", Text = $"{d.CardId} asked: {d.Question} → {d.Outcome}" },
        _ => null,
    };

    static ItemRecord ToolRecord(ToolItem t)
    {
        var (images, copies) = t.SavedPictures();
        var copied = copies is not null || t.ImageCopy is not null;
        return new() { Kind = "tool", Name = t.Name, Summary = t.Summary, ImagePath = t.ImagePath, Removed = t.Removed, Added = t.Added, Preview = t.Preview,
            Result = t.Result, Bad = t.IsError, Images = images, ImageCopy = t.ImageCopy, ImageCopies = copies, Machine = copied ? t.Machine : null };
    }

    (string Store, long At, PictureHome Home)? _pictureHome;
    public long PictureHomeKeptMs { get; set; } = 30_000;

    public PictureHome? PictureHome()
    {
        if (StoreFolder is not { } store) return null;
        var now = Services.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        if (_pictureHome is { } kept && kept.Store == store && now - kept.At < PictureHomeKeptMs) return kept.Home;
        var home = new PictureHome(AgentStore.AgentFolder(store, Id), store);        _pictureHome = (store, now, home);
        return home;
    }

    TranscriptItem WithShell(TranscriptItem item)
    {
        if (item is ToolItem t) t.ShellSource = () => Shell;
        return item;
    }

    public IShellOpen Shell { get; set; } = NoShellOpen.Instance;

    TranscriptItem FromRecord(ItemRecord r, IFileStore files) => r.Kind switch
    {
        "user" => new UserItem(r.Text, files),
        "text" => new TextItem(r.Text),
        "tool" => ToolItem.Restore(Services, r),
        _ => new NoteItem(r.Text, r.Bad),
    };

    void On(AgentEvent e)
    {
        using var timing = StallWatch.Shared.Section("Agent event " + e.GetType().Name);
        if (e is TurnFinished { NoTurn: false } used) NoteTokens(used);
        Stages.Mark(StartStages.FirstOutput, e.GetType().Name);
        _stallTold = false;
        if (_phase.Length > 0) { var wasQuiet = IsQuiet; _lastOutput = Now; if (wasQuiet) RefreshPhase(); }
        switch (e)
        {
            case TurnFinished { NoTurn: true }:
                break;
            case SessionStarted s:
                _session?.Timings?.Describe(Purpose ?? (Wrap is not null ? "fettle" : AgentPurposes.Chat));
                Model = s.Model;
                if (_model is null && _runModel is null && !_args.Contains("--model")) NameDefaultModel(s.Model);
                SessionId = s.SessionId;
                _started = true;
                OnSubscription = s.OnSubscription;
                Billing = s.OnSubscription ? "on your subscription" : $"API key ({s.ApiKeySource})";
                if (s.PermissionMode.Length > 0) ShowMode(s.PermissionMode);
                State = AgentState.Working;
                SetPhase("thinking");
                Save();
                break;
            case BackgroundTasks b:
                Background = b.Running;
                break;
            case ModeChanged m:
                ShowMode(m.Mode);
                if (_mode is not null) _mode = m.Mode == AgentChoices.Default ? null : m.Mode;
                break;
            case ModelChanged mc:
                Model = mc.Model;
                Items.Add(new NoteItem($"Model now {mc.Model}", false));
                break;
            case ControlFailed cf:
                Items.Add(new NoteItem($"Couldn't change that: {cf.Error}", true));
                break;
            case AssistantDelta d:
                var growing = Streamed(i => i.Block == (d.MessageId, d.Index));
                if (growing is null) Items.Add(growing = new TextItem(d.Text) { Partial = true, Block = (d.MessageId, d.Index) });
                else
                {
                    growing.Text += d.Text;
                    growing.Partial = true;
                }
                if (_phase != "writing" && State == AgentState.Working) SetPhase("writing");
                Volatile.Write(ref _streamedLength, growing.Text.Length);
                if (Working) Activity = OneLine(growing.Text);
                break;
            case AssistantText t:
                if (Streamed(i => Whole(i, t)) is { } partial)
                {
                    partial.Text = t.Text;
                    partial.Partial = false;
                }
                else Items.Add(new TextItem(t.Text) { Block = (t.MessageId ?? "", -1) });
                if (Working) { Activity = OneLine(t.Text); SetPhase("thinking"); }
                break;
            case ToolCall c:
                WatchTests(c);
                ToolItem item;
                using (StallWatch.Shared.Section("ToolItem.From")) item = ToolItem.From(Services, c, PictureHome());
                item.ShellSource = () => Shell;
                _tools[c.Id] = item;
                using (StallWatch.Shared.Section("Items.Add")) Items.Add(item);
                Steps++;
                if (State == AgentState.Working) SetPhase(c.Name);
                Activity = OneLine(item.Summary.Length > 0 ? $"{c.Name}: {item.Summary}" : c.Name);
                break;
            case ToolResult r when _tools.TryGetValue(r.ToolUseId, out var tool):
                SettleTests(r);
                using (StallWatch.Shared.Section("ToolItem.SetResult")) tool.SetResult(r, Cwd, FileStore, Services.Environment, Clock, PictureHome());
                if (State == AgentState.Working) SetPhase("thinking");
                break;
            case PermissionAsked { ToolName: "AskUserQuestion" } q:
                var question = new QuestionItem(q, this, Cwd);
                Items.Add(question);
                Activity = OneLine(question.Questions.FirstOrDefault()?.Question ?? "has a question");
                State = AgentState.NeedsYou; ClearPhase();
                Notify?.Invoke("has a question", question.Questions.FirstOrDefault()?.Question ?? "");
                break;
            case PermissionAsked p:
                var perm = new PermissionItem(p, this);
                Items.Add(perm);
                Activity = OneLine($"wants {p.ToolName}: {perm.Summary}");
                State = AgentState.NeedsYou;
                Notify?.Invoke($"wants to use {p.ToolName}", perm.Summary);
                break;
            case UsageLimited u when u.Rejected:
                _rejected = u;
                break;
            case TurnFinished f when IsLimit(f):
                SettleStreamed();
                _autoResumed = false;
                _resuming = false;
                OutOfUsage(f);
                KeepConversation();
                CarryBranch();
                break;
            case TurnFinished f when _resuming && ResumeFallback.RefusedTurn(_started, f.IsError, f.Text) is { } refused:
                SettleStreamed();
                StartFresh(refused, _resumeMessage ?? ResumeFallback.CarryOn);
                break;
            case TurnFinished f:
                SettleStreamed();
                _autoResumed = false;
                _resuming = false;
                if (f.IsError) Items.Add(new NoteItem(f.Text, true));
                var took = _session?.Timings?.LastTurn is { Length: > 0 } spent ? $" · {spent}" : "";
                Items.Add(new NoteItem(!OnSubscription && f.CostUsd is { } cost ? $"Turn done{took} · ${cost:0.000} (API key)" : $"Turn done{took}", false));
                TurnFailed = f.IsError;
                Activity = OneLine(f.IsError ? f.Text : Items.OfType<TextItem>().LastOrDefault()?.Text ?? f.Text);
                MarkTurnEnded();
                State = AgentState.Idle; ClearPhase();
                Save();
                KeepConversation();
                CarryBranch();
                TurnEnded?.Invoke(f.IsError);
                Notify?.Invoke(f.IsError ? NotificationEntry.Failed : NotificationEntry.Finished,
                    Items.OfType<TextItem>().LastOrDefault()?.Text ?? f.Text);
                break;
            case SessionExited x when _resuming && ResumeFallback.RefusedExit(_started, x.ExitCode, x.Stderr) is { } refused:
                StartFresh(refused, _resumeMessage ?? ResumeFallback.CarryOn);
                break;
            case SessionExited x:
                _resuming = false;
                var ended = StartFailure.Is(x.ExitCode, null, x.Stderr)
                    ? $"Session ended: Claude couldn't start ({SyncRound.ExitText(x.ExitCode)}). Send a message to try again."
                    : $"Session ended ({x.ExitCode}) {Last(x.Stderr)}";
                if (x.ExitCode != 0) Items.Add(new NoteItem(ended, true));
                _session = null;
                Background = [];
                SettleStreamed();
                if (x.ExitCode != 0) Activity = OneLine(ended);
                MarkTurnEnded(); ClearPhase();
                State = SessionId is not null && x.ExitCode == 0 ? AgentState.Saved : AgentState.Exited;
                Save();
                KeepConversation();
                TurnEnded?.Invoke(true);
                break;
        }
    }

    int _streamedLength;

    static bool Whole(TextItem streamed, AssistantText t)
    {
        var starts = t.Text.StartsWith(streamed.Text.Trim(), StringComparison.Ordinal);
        return t.MessageId is { Length: > 0 } id && streamed.Block.MessageId is { Length: > 0 } was
            ? id == was && (streamed.Partial || starts)
            : streamed.Partial && starts;
    }

    TextItem? Streamed(Func<TextItem, bool> match)
    {
        for (var i = Items.Count - 1; i >= 0 && i >= Items.Count - 20; i--)
            if (Items[i] is TextItem { Block.MessageId: not null } t && match(t)) return t;
        return null;
    }

    void SettleStreamed()
    {
        for (var i = Items.Count - 1; i >= 0 && i >= Items.Count - 20; i--)
            if (Items[i] is TextItem { Partial: true } t) t.Partial = false;
    }

    bool IsLimit(TurnFinished f) =>
        UsageLimit.StoppedByLimit(f.IsError, f.Text, _rejected is not null, Items.OfType<TextItem>().LastOrDefault()?.Text);

    void OutOfUsage(TurnFinished f)
    {
        var text = f.Text.Length > 0 ? f.Text : Items.OfType<TextItem>().LastOrDefault()?.Text ?? "";
        var now = Services.Clock.GetLocalNow();
        LimitResets = _rejected?.ResetsAt is { } r && r > now.AddDays(-1) ? r : UsageLimit.ResetFrom(text, now);
        if (Items.LastOrDefault() is not TextItem said || said.Text != text.Trim()) Items.Add(new NoteItem(text.Length > 0 ? text : "Out of usage", true));
        TurnFailed = true;
        LimitHit = true;
        MarkTurnEnded();
        State = AgentState.Idle;
        var again = UsageLimit.CarriesOnByItself(_continuing, InFlow, AutoContinue?.Invoke() == true);
        if (again) WaitFor(UsageLimit.ContinueAt(LimitResets, text, now));
        Activity = LimitLine;
        Save();
        if (!again) TurnEnded?.Invoke(true);
    }

    internal static string OneLine(string? s, int max = 90)
    {
        var line = (s ?? "").Split(NewLines, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        line = line.TrimStart('#', '*', ' ');
        return line.Length > max ? line[..max].TrimEnd() + "…" : line;
    }
    static readonly char[] NewLines = [(char)13, (char)10];
    public string LastReply()
    {
        var since = Items.Count;
        while (since > 0 && Items[since - 1] is not UserItem) since--;
        return string.Join("\n\n", Items.Skip(since).OfType<TextItem>().Select(t => t.Text));
    }

    public void AddNote(string text, bool bad = false)
    {
        Items.Add(new NoteItem(text, bad));
        Save();
    }

    static string Last(string s) => string.Join(" ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(3));

    void Deliver(AgentSession session, string text) => session.Send(text, MessageImages.In(text, FileStore));

    public ObservableCollection<AttachedImage> Attachments => SendPictures.Items;
    public bool HasAttachments => Attachments.Count > 0;

    PictureAttachments SendPictures => _sendPictures ??= MakePictures();
    PictureAttachments? _sendPictures;

    PictureAttachments MakePictures()
    {
        var p = new PictureAttachments(FileStore, () => MessageImages.PastedPath(StoreFolder, Id, Path.Combine(InstanceConfig.Folder(Services.Environment, Services.Files), "shots"), Services.Clock.GetLocalNow().DateTime, FileStore),
            why => Items.Add(new NoteItem(why, true)));
        p.Changed += () => OnPropertyChanged(nameof(HasAttachments));
        return p;
    }

    public bool Attach(string path) => SendPictures.Attach(path);

    public bool AttachBitmap(Bitmap image) => SendPictures.AttachBitmap(image);

    public void KeepAttachments(AgentViewModel from)
    {
        foreach (var a in from.Attachments) Attach(a.Path);
    }

    [RelayCommand]
    void RemoveAttachment(AttachedImage? a) => SendPictures.Remove(a);

    [RelayCommand]
    void Send()
    {
        var typed = Compose.Trim();
        if (typed.Length == 0 && Attachments.Count == 0) return;
        if (RunningOn is { } busy) { Activity = busy; return; }
        var text = MessageImages.With(typed.Length == 0 ? "What do you make of this picture?" : typed, SendPictures.Take());
        Compose = "";
        if (Wrap is not null) { Say(text, Wrap(text)); return; }
        _autoResumed = false;
        ClaimToSend();
        Items.Add(new UserItem(text, FileStore));
        if (_whilePicking is not null && !_ended) { _whilePicking.Add(text); return; }
        if (_bringingIn is not null) { _bringingIn.Add(text); return; }
        if (_session is null) { Resume(text); return; }
        Deliver(_session, text);
        TurnBegins("Thinking…");
        State = AgentState.Working;
    }

    [RelayCommand]
    void Draw()
    {
        var about = Compose.Trim();
        Compose = "";
        var sent = ClaudeDraw.AskToDraw(about);
        Say(about.Length == 0 ? "✎ I want to draw something for you" : $"✎ I want to draw something for you: {about}", Wrap is null ? sent : Wrap(sent));
    }

    public string? MistakeLogFile { get; set; }
    public IFileStore FileStore { get; }
    public string? ProjectName { get; set; }

    [RelayCommand]
    void Mistake()
    {
        if (MistakeLogFile is null) return;
        try { MistakeLog.Ensure(MistakeLogFile, ProjectName ?? "This project", FileStore); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Items.Add(new NoteItem($"Couldn't make the mistake log: {e.Message}", true));
            return;
        }
        var what = Compose.Trim();
        Compose = "";
        var sent = MistakeLog.AskToLog(MistakeLogFile, what);
        Say(what.Length == 0 ? "✗ That was a mistake: log it" : $"✗ That was a mistake: {what}", Wrap is null ? sent : Wrap(sent));
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCatchUp))] public partial string? CatchUpText { get; set; }
    public bool HasCatchUp => !string.IsNullOrEmpty(CatchUpText);
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CatchUpCommand))] public partial bool CatchingUp { get; set; }

    [RelayCommand(CanExecute = nameof(CanCatchUp))]
    async Task CatchUp()
    {
        CatchingUp = true;
        CatchUpText = "Catching you up…";
        try
        {
            var entries = Items.Select(CatchUpEntryOf).OfType<CatchUpEntry>().ToList();
            var asks = PendingAsks.OfType<QuestionItem>().SelectMany(q => q.Questions.Select(g => g.Question))
                .Concat(PendingAsks.OfType<PermissionItem>().Select(p => $"may it use {p.Tool}: {p.Summary}")).ToList();
            var state = StateLine;
            var launcher = Launcher;
            CatchUpText = await Task.Run(() => Darg.Core.Agents.CatchUp.Make(entries, asks, state, launcher: launcher));
        }
        finally { CatchingUp = false; }
    }
    bool CanCatchUp() => !CatchingUp;

    static CatchUpEntry? CatchUpEntryOf(TranscriptItem i) => i switch
    {
        UserItem u => new(Darg.Core.Agents.CatchUp.You, u.Words),
        TextItem t => new(Darg.Core.Agents.CatchUp.Agent, t.Text),
        ToolItem s => new(Darg.Core.Agents.CatchUp.Step, $"{s.Name}: {s.Summary}"),
        NoteItem n => new(Darg.Core.Agents.CatchUp.Note, n.Text),
        _ => null,
    };

    [RelayCommand]
    void DismissCatchUp() => CatchUpText = null;

    [RelayCommand]
    void Stop() => _session?.Interrupt();

    [RelayCommand]
    void Close() => CloseSession();

    public bool CloseSession(string? by = null)
    {
        if (_session is null) return false;
        var mid = Working || NeedsYou;
        End(stopWaiting: false);
        var who = by is null ? "Session closed" : $"Session closed by {by}";
        Items.Add(new NoteItem(SessionId is null ? $"{who} before it began; start a new agent to carry on."
            : mid ? $"{who} mid-turn{ClosedTail}" : who + ClosedTail, false));
        Save();
        return true;
    }

    public void End(bool stopWaiting = true)
    {
        _ended = true;
        if (stopWaiting) _waitTimer?.Stop();
        _slot?.TrySetResult();
        if (_heldResume is not null) { _heldResume = null; _slot = null; if (State == AgentState.Pending) State = AgentState.Saved; }
        if (_bringingIn is not null) { _bringingIn = null; _prepared = null; State = SessionId is not null ? AgentState.Saved : AgentState.Exited; }
        MarkTurnEnded();
        var s = _session;
        if (s is null) return;
        _session = null;
        Background = [];
        foreach (var p in Items.OfType<PermissionItem>().Where(p => p.Pending)) p.Decision = "No answer (session closed)";
        foreach (var q in Items.OfType<QuestionItem>().Where(q => q.Pending)) q.Sent = true;
        State = SessionId is not null ? AgentState.Saved : AgentState.Exited;
        _ending = s.DisposeAsync().AsTask();
    }

    internal void Answered(TranscriptItem item, Action<AgentSession> respond)
    {
        if (_session is null) return;
        respond(_session);
        var waiting = Items.OfType<IPending>().Any(p => p.Pending);
        if (!waiting) { Activity = "Carrying on…"; AsksSettled?.Invoke(); }
        State = waiting ? AgentState.NeedsYou : AgentState.Working;
    }

    internal static bool IsImage(string? path) => path is not null && ImageExts.Contains(Path.GetExtension(path));


    public IEnumerable<CardDecisionItem> OpenDecisions => Items.OfType<CardDecisionItem>().Where(i => i.Open);

    public CardDecisionItem ShowDecision(string cardId, CardDecision decision, Func<string, string, string, string?> decide)
    {
        var shown = OpenDecisions.FirstOrDefault(i => i.CardId == cardId);
        if (shown is not null && shown.Decision.Format() == decision.Format()) return shown;
        if (shown is not null) Items.Remove(shown);
        var item = new CardDecisionItem(cardId, decision, decide, this);
        Items.Add(item);
        if (!Working && !NeedsYou) Activity = OneLine($"{cardId} waits on your decision: {decision.Question}");
        return item;
    }

    public bool AsksQuestion => Open && Items.OfType<QuestionItem>().Any(q => q.Pending);

    public IReadOnlyList<TranscriptItem> PendingAsks => !Open ? [] :
        Items.Where(i => i is QuestionItem { Pending: true } or PermissionItem { Pending: true }).ToList();

    public void SettleQuestions(string shown, string message)
    {
        foreach (var q in Items.OfType<QuestionItem>().Where(q => q.Pending).ToList()) q.Settle(shown, message);
    }

    public void CloseDecision(string cardId, string how)
    {
        foreach (var item in OpenDecisions.Where(i => i.CardId == cardId).ToList()) item.Close(how);
    }
}

public sealed partial class CardDecisionItem : TranscriptItem
{
    readonly Func<string, string, string, string?> _decide;
    readonly AgentViewModel _agent;
    public string CardId { get; }
    public CardDecision Decision { get; }
    public string Header => $"{CardId} waits on your decision";
    public string Question => Decision.Question;
    public string Context => Decision.Context;
    public bool HasContext => Context.Length > 0;
    public IReadOnlyList<QuestionOption> Options { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Open))] public partial string? Outcome { get; set; }
    public bool Open => Outcome is null;
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendOwnCommand))] public partial string OwnAnswer { get; set; } = "";

    public CardDecisionItem(string cardId, CardDecision decision, Func<string, string, string, string?> decide, AgentViewModel agent)
    {
        CardId = cardId; Decision = decision; _decide = decide; _agent = agent;
        Options = decision.Options.OrderByDescending(o => o.Recommended)
            .Select(o => new QuestionOption(o.Recommended ? o.Label + " (recommended)" : o.Label,
                (o.Description.Length > 0 ? o.Description + " " : "") + o.ActionText, false, () => Pick(o.Label))).ToList();
    }

    public void Pick(string answer)
    {
        if (!Open) return;
        var option = Decision.OptionFor(answer);
        if (_decide(CardId, answer, "") is { } error) { Note = error; return; }
        if (option?.Action == DecisionAction.Stay) { Note = $"{option.Label}: it stays in the attention column for now."; return; }
        Outcome = $"You picked: {option?.Label ?? answer.Trim()}";
        Note = "";
        _agent.Activity = $"{CardId}: you picked {option?.Label ?? answer.Trim()}";
    }

    public void Close(string how)
    {
        if (!Open) return;
        Outcome = how; Note = "";
        if (_agent.Activity.StartsWith($"{CardId} waits on your decision", StringComparison.Ordinal))
            _agent.Activity = AgentViewModel.OneLine($"{CardId}: {char.ToLowerInvariant(how[0])}{how[1..]}");
    }

    bool CanSendOwn => Open && !string.IsNullOrWhiteSpace(OwnAnswer);
    [RelayCommand(CanExecute = nameof(CanSendOwn))] void SendOwn() => Pick(OwnAnswer.Trim());
}

public abstract class TranscriptItem : ObservableObject;
public interface IPending { bool Pending { get; } }

public sealed class UserItem(string text, IFileStore files) : TranscriptItem
{
    public string Text { get; } = text;
    public string Words => MessageImages.Words(Text);
    public bool HasWords => Words.Length > 0;
    public IReadOnlyList<Bitmap> Pictures => _pictures ??= MessageImages.In(Text, files).Select(p => AttachedImage.Thumb(p, files)).OfType<Bitmap>().ToList();
    IReadOnlyList<Bitmap>? _pictures;
}

public sealed record AttachedImage(string Path, Bitmap? Thumbnail)
{
    public const long MaxBytes = 3_500_000;
    public const int MaxSide = 1568;

    public string Name => System.IO.Path.GetFileName(Path);

    public static Bitmap? Thumb(string path, IFileStore files)
    {
        try { using var s = new MemoryStream(files.ReadAllBytes(path)); return Bitmap.DecodeToHeight(s, 120); }
        catch (Exception) { return null; }
    }
}
public sealed partial class TextItem(string text) : TranscriptItem
{
    [ObservableProperty] string _text = text;
    public bool Partial { get; set; }
    internal (string? MessageId, int Index) Block { get; set; }
}
public sealed class NoteItem(string text, bool bad) : TranscriptItem
{
    public string Text { get; } = text;
    public bool Bad { get; } = bad;
}

public sealed partial class ToolItem : TranscriptItem
{
    internal Func<IShellOpen> ShellSource { get; set; } = () => NoShellOpen.Instance;
    public required string Name { get; init; }
    public required string Summary { get; init; }
    public Bitmap? Image { get; init; }
    public string? ImagePath { get; init; }
    public string? Removed { get; init; }
    public string? Added { get; init; }
    public string? Preview { get; init; }
    public bool HasImage => Image is not null;
    public MachineMark? Machine { get; init; }
    public string? ImageCopy { get => Volatile.Read(ref _imageCopy); private set => Volatile.Write(ref _imageCopy, value); }
    string? _imageCopy;
    public string? CopyNote { get; private set; }
    public bool HasCopyNote => CopyNote is not null;
    public bool HasDiff => Removed is not null || Added is not null;
    public bool HasPreview => Preview is not null;
    public string? ArtifactPath { get; init; }
    public bool HasArtifact => ArtifactPath is not null;
    [RelayCommand] void OpenArtifact() { if (ArtifactPath is not null) ArtifactHost.Open(ArtifactPath); }
    [ObservableProperty] public partial string? Result { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Ok))] public partial bool IsError { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Ok))] public partial bool Done { get; set; }
    public bool Ok => Done && !IsError;
    [ObservableProperty] public partial bool Expanded { get; set; }
    [RelayCommand] void ToggleExpanded() => Expanded = !Expanded;

    public ObservableCollection<PreviewImage> Gallery { get; } = [];
    [ObservableProperty] public partial bool HasGallery { get; set; }
    readonly List<StepPicture> _pictures = [];
    public string InputText { get; init; } = "";
    public bool ReadsPicture { get; init; }
    internal IFileStore Files { get; init; } = null!;

    public void SetResult(ToolResult r, string cwd, IFileStore files, IEnvironment env, TimeProvider clock, PictureHome? home = null)
    {
        Done = true;
        IsError = r.IsError;
        if (r.IsError || Name is "Bash" or "PowerShell" or "Grep" or "Glob")
            Result = r.Text.Length > 1200 ? r.Text[..1200] + "\n…" : r.Text;
        if (r.IsError) return;
        foreach (var bytes in ReadsPicture ? [] : r.Images ?? [])
        {
            try
            {
                var dir = home is null ? Path.Combine(env.TempFolder, "darg-previews") : AgentPictures.Folder(home.AgentFolder);
                files.CreateDirectory(dir);
                var file = Path.Combine(dir, AgentPictures.NewName(clock));
                files.WriteAllBytes(file, bytes);
                AddPreview(file);
            }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        }
        if (Name is "Glob" or "Grep") return;
        foreach (var p in ImagePaths.Find(r.Text + "\n" + InputText, cwd, files))
            if (!string.Equals(p, ImagePath, StringComparison.OrdinalIgnoreCase) && AddPreview(p) is { } shown && home is not null)
                KeepCopy(files, home, p, shown.Thumb, copy => shown.Picture.Copy = copy);
    }

    public PreviewImage? AddPreview(string path) => Show(new StepPicture(path, null), path, null);

    PreviewImage? Show(StepPicture picture, string file, string? note)
    {
        if (_pictures.Any(g => string.Equals(g.Original, picture.Original, StringComparison.OrdinalIgnoreCase))) return null;
        if (Gallery.Count >= 12) return null;
        try
        {
            using var f = new MemoryStream(Files.ReadAllBytes(file));
            var shown = new PreviewImage(picture, file, Bitmap.DecodeToHeight(f, 260), () => ShellSource(), Files, note);
            _pictures.Add(picture);
            Gallery.Add(shown);
            HasGallery = true;
            return shown;
        }
        catch (Exception) { return null; }
    }

    static void KeepCopy(IFileStore files, PictureHome home, string original, Bitmap shown, Action<string> done)
    {
        var dir = AgentPictures.Folder(home.AgentFolder);
        var size = $"{shown.PixelSize.Width}x{shown.PixelSize.Height}";
        var task = Task.Run(() =>
        {
            try
            {
                var copy = Path.Combine(dir, AgentPictures.CopyName(original, home.Full, size));
                if (!AgentPictures.NeedsCopy(original, home.AgentFolder, home.Tokens)) return;
                if (!files.Exists(copy))
                {
                    files.CreateDirectory(dir);
                    var tmp = copy + ".tmp";
                    if (home.Full) files.Copy(original, tmp, overwrite: true);
                    else
                    {
                        using var png = new MemoryStream();
                        shown.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        files.WriteAllBytes(tmp, png.ToArray());
                    }
                    files.Move(tmp, copy, overwrite: true);
                }
                done(copy);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}");  }
        });
        lock (Copying) { Copying.RemoveAll(t => t.IsCompleted); Copying.Add(task); }
    }

    static readonly List<Task> Copying = [];

    public static void WaitForCopies(TimeSpan timeout)
    {
        Task[] all;
        lock (Copying) all = [.. Copying];
        Task.WaitAll(all, timeout);
    }

    public (List<string>? Images, List<string?>? Copies) SavedPictures()
    {
        if (_pictures.Count == 0) return (null, null);
        var copies = _pictures.Select(p => p.Copy).ToList();
        return (_pictures.Select(p => p.Original).ToList(), copies.Any(c => c is not null) ? copies : null);
    }

    public void Rebase(string from, string to)
    {
        if (ImageCopy is { } c) ImageCopy = AgentPictures.Rebase(c, from, to);
        foreach (var p in _pictures)
        {
            p.Original = AgentPictures.Rebase(p.Original, from, to);
            if (p.Copy is { } pc) p.Copy = AgentPictures.Rebase(pc, from, to);
        }
        foreach (var g in Gallery) g.File = AgentPictures.Rebase(g.File, from, to);
    }

    public static ToolItem From(DesktopSeams services, ToolCall c, PictureHome? home = null)
    {
        string? S(string k) => (string?)c.Input[k];
        var path = S("file_path") ?? S("notebook_path") ?? S("path");
        var summary = S("command") ?? S("description") ?? path ?? S("pattern") ?? S("query") ?? S("url") ?? S("skill") ?? "";
        if (summary.Length > 160) summary = summary[..160] + "…";
        Bitmap? image = null;
        if (AgentViewModel.IsImage(path) && c.Name is "Read" or "Write" or "Edit")
            image = TryLoad(path!, services.Files);
        string? removed = null, added = null, preview = null;
        if (c.Name == "Edit") { removed = Clip(S("old_string")); added = Clip(S("new_string")); }
        if (c.Name == "MultiEdit" && c.Input["edits"] is JsonArray edits)
        {
            removed = Clip(string.Join("\n···\n", edits.Select(x => (string?)x?["old_string"])));
            added = Clip(string.Join("\n···\n", edits.Select(x => (string?)x?["new_string"])));
        }
        if (c.Name == "Write" && image is null) preview = Clip(S("content"));
        var item = new ToolItem { Name = c.Name, Summary = summary, Image = image, ImagePath = image is null ? null : path,
            Removed = removed, Added = added, Preview = preview, InputText = c.Input.ToJsonString(), ArtifactPath = ArtifactIn(c.Name, path, services.InstanceFolder, services.Files), Machine = services.Machine,
            ReadsPicture = c.Name == "Read" && image is not null, Files = services.Files };
        if (image is not null && home is not null) KeepCopy(services.Files, home, path!, image, copy => item.ImageCopy = copy);
        return item;
    }

    public static ToolItem Restore(DesktopSeams services, ItemRecord r)
    {
        var fromCopies = new List<string>();
        Bitmap? image = null;
        if (AgentViewModel.IsImage(r.ImagePath))
        {
            if (services.Files.Exists(r.ImagePath!)) image = TryLoad(r.ImagePath!, services.Files);
            else if (r.ImageCopy is { } c && services.Files.Exists(c) && TryLoad(c, services.Files) is { } fromCopy) { image = fromCopy; fromCopies.Add(r.ImagePath!); }
        }
        var item = new ToolItem
        {
            Name = r.Name ?? "", Summary = r.Summary ?? "", Image = image, ImagePath = r.ImagePath, Machine = r.Machine,
            Removed = r.Removed, Added = r.Added, Preview = r.Preview, Result = r.Result, IsError = r.Bad, Done = true,
            ArtifactPath = ArtifactIn(r.Name, r.Summary, services.InstanceFolder, services.Files), Files = services.Files,
        };
        item.ImageCopy = r.ImageCopy;
        var images = r.Images ?? [];
        for (var i = 0; i < images.Count; i++)
        {
            var picture = new StepPicture(images[i], r.ImageCopies is { } cs && i < cs.Count ? cs[i] : null);
            if (services.Files.Exists(picture.Original)) { if (item.Show(picture, picture.Original, null) is null) item.Keep(picture); }
            else if (picture.Copy is { } copy && services.Files.Exists(copy) && item.Show(picture, copy, item.WhereOriginal([picture.Original], services.Machine)) is not null)
                fromCopies.Add(picture.Original);
            else item.Keep(picture);
        }
        item.CopyNote = fromCopies.Count == 0 ? null : item.WhereOriginal(fromCopies, services.Machine);
        return item;
    }

    void Keep(StepPicture picture)
    {
        if (!_pictures.Any(g => string.Equals(g.Original, picture.Original, StringComparison.OrdinalIgnoreCase))) _pictures.Add(picture);
    }

    string WhereOriginal(IReadOnlyList<string> originals, MachineMark here)
    {
        var one = originals.Count == 1;
        var lead = one ? "Shown from a copy kept with the agent: the original" : "Shown from copies kept with the agent: the originals";
        if (Machine is not { } there || Machines.IsThis(there, here))
            return one ? $"{lead}, {originals[0]}, isn't on this machine any more." : $"{lead} aren't on this machine any more.";
        var where = Machines.Label(there, here);
        return one ? $"{lead} is on {where}, at {originals[0]}." : $"{lead} are on {where}.";
    }

    static string? ArtifactIn(string? tool, string? path, string instanceFolder, IFileStore files) =>
        tool is "Write" or "Edit" or "MultiEdit" && path is not null && ArtifactStore.Owner(path, instanceFolder, files) is not null ? path : null;

    static string? Clip(string? s)
    {
        if (s is null) return null;
        var lines = s.Replace("\r\n", "\n").Split('\n');
        return lines.Length > 40 ? string.Join("\n", lines.Take(40)) + $"\n… {lines.Length - 40} more lines" : s;
    }

    static Bitmap? TryLoad(string path, IFileStore files)
    {
        try { using var f = new MemoryStream(files.ReadAllBytes(path)); return Bitmap.DecodeToWidth(f, 520); }
        catch (Exception) { return null; }
    }
}

public sealed partial class PermissionItem : TranscriptItem, IPending
{
    readonly PermissionAsked _ask;
    readonly AgentViewModel _agent;
    public string Tool => _ask.ToolName;
    public string Summary { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Pending))] public partial string? Decision { get; set; }
    public bool Pending => Decision is null;

    public PermissionItem(PermissionAsked ask, AgentViewModel agent)
    {
        _ask = ask; _agent = agent;
        var i = ask.Input;
        Summary = (string?)i["command"] ?? (string?)i["file_path"] ?? (string?)i["url"] ?? i.ToJsonString();
        if (Summary.Length > 400) Summary = Summary[..400] + "…";
    }

    [RelayCommand] void Allow() { Decision = "Allowed"; _agent.Answered(this, s => s.Allow(_ask.RequestId, _ask.Input)); }
    [RelayCommand] void Deny() { Decision = "Denied"; _agent.Answered(this, s => s.Deny(_ask.RequestId, "The person said no.")); }
}

public sealed partial class QuestionItem : TranscriptItem, IPending
{
    readonly PermissionAsked _ask;
    readonly AgentViewModel _agent;
    readonly Dictionary<string, string> _answers = [];
    public ObservableCollection<QuestionGroup> Questions { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Pending))] public partial bool Sent { get; set; }
    public bool Pending => !Sent;

    public QuestionItem(PermissionAsked ask, AgentViewModel agent, string? cwd = null)
    {
        _ask = ask; _agent = agent;
        foreach (var q in ask.Input["questions"] as JsonArray ?? [])
        {
            var text = (string?)q?["question"] ?? "";
            var multi = (bool?)q?["multiSelect"] == true;
            QuestionGroup? group = null;
            var opts = (q?["options"] as JsonArray ?? []).Select(o =>
            {
                var label = (string?)o?["label"] ?? "";
                return new QuestionOption(label, (string?)o?["description"] ?? "", multi, () => group!.Choose(label));
            }).ToList();
            group = new QuestionGroup((string?)q?["header"] ?? "", text, opts, multi, this);
            var about = text + "\n" + string.Join("\n", (q?["options"] as JsonArray ?? []).Select(o => (string?)o?["label"] + "\n" + (string?)o?["description"]));
            foreach (var path in ImagePaths.Find(about, cwd, _agent.FileStore, 4))
                try { using var f = new MemoryStream(_agent.FileStore.ReadAllBytes(path)); group.Pictures.Add(new DecisionPicture(Bitmap.DecodeToWidth(f, 720), path)); }
                catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            Questions.Add(group);
        }
    }

    internal void Settle(string shown, string message)
    {
        if (Sent) return;
        Sent = true;
        foreach (var g in Questions) g.Chosen ??= shown;
        _agent.Answered(this, s => s.Deny(_ask.RequestId, message));
    }

    internal void Pick(string question, string label)
    {
        if (Sent) return;
        _answers[question] = label;
        foreach (var g in Questions.Where(g => g.Question == question)) g.Chosen = label;
        if (Questions.All(g => _answers.ContainsKey(g.Question)))
        {
            Sent = true;
            _agent.Answered(this, s => s.Answer(_ask.RequestId, _ask.Input, _answers));
        }
    }
}

public sealed partial class QuestionGroup(string header, string question, IReadOnlyList<QuestionOption> options, bool multiSelect, QuestionItem owner) : ObservableObject
{
    public string Header { get; } = header;
    public string Question { get; } = question;
    public IReadOnlyList<QuestionOption> Options { get; } = options;
    public bool MultiSelect { get; } = multiSelect;
    public List<DecisionPicture> Pictures { get; } = [];
    public bool HasPictures => Pictures.Count > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowSendPicks))] public partial string? Chosen { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendOwnCommand))] public partial string OwnAnswer { get; set; } = "";

    public bool ShowSendPicks => MultiSelect && Chosen is null;

    internal void Choose(string label)
    {
        if (!MultiSelect) { owner.Pick(Question, label); return; }
        var option = Options.First(o => o.Label == label);
        option.IsSelected = !option.IsSelected;
        SendPicksCommand.NotifyCanExecuteChanged();
    }

    bool CanSendPicks => Options.Any(o => o.IsSelected);
    [RelayCommand(CanExecute = nameof(CanSendPicks))] void SendPicks() =>
        owner.Pick(Question, string.Join(", ", Options.Where(o => o.IsSelected).Select(o => o.Label)));

    bool CanSendOwn => !string.IsNullOrWhiteSpace(OwnAnswer);
    [RelayCommand(CanExecute = nameof(CanSendOwn))] void SendOwn() => owner.Pick(Question, OwnAnswer.Trim());
}

public sealed partial class QuestionOption(string label, string description, bool multiSelect, Action choose) : ObservableObject
{
    public string Label { get; } = label;
    public string Description { get; } = description;
    public bool MultiSelect { get; } = multiSelect;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public IRelayCommand Command { get; } = new RelayCommand(choose);
}

public sealed class StepPicture(string original, string? copy)
{
    public string Original { get; set; } = original;
    public string? Copy { get => Volatile.Read(ref _copy); set => Volatile.Write(ref _copy, value); }
    string? _copy = copy;
}

public sealed class PictureHome
{
    readonly Lazy<(PathTokens Tokens, bool Full)> _look;

    public PictureHome(string agentFolder, string storeFolder)
        : this(agentFolder, () => (PathTokens.ForStore(storeFolder, AgentStore.PlaceOf(storeFolder)?.Home), AgentPictures.Full(storeFolder))) { }

    public PictureHome(string agentFolder, Func<(PathTokens Tokens, bool Full)> look)
    {
        AgentFolder = agentFolder;
        _look = new(look, LazyThreadSafetyMode.PublicationOnly);
    }

    public string AgentFolder { get; }
    public PathTokens Tokens => _look.Value.Tokens;
    public bool Full => _look.Value.Full;
    public bool Looked => _look.IsValueCreated;
}

public sealed class PreviewImage(StepPicture picture, string file, Bitmap thumb, Func<IShellOpen> shell, IFileStore files, string? note = null)
{
    public StepPicture Picture { get; } = picture;
    public string File { get; set; } = file;
    public string Path => Picture.Original;
    public Bitmap Thumb { get; } = thumb;
    public string Name { get; } = System.IO.Path.GetFileName(picture.Original);
    public string Tip { get; } = note ?? picture.Original;
    public IRelayCommand OpenCommand => new RelayCommand(() =>
    {
        var open = files.Exists(Picture.Original) ? Picture.Original : File;
        shell().Open(open);
    });
}

public sealed partial class AgentBoardTab(AgentsViewModel agents, string? board) : ObservableObject
{
    public string? Board { get; } = board;
    public string Name => Board ?? "All";
    [ObservableProperty] public partial bool IsShown { get; set; }
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Pick() { var ctrl = agents.TabCtrl; agents.TabCtrl = false; agents.PickBoard(Board, ctrl); }
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Toggle() { if (Board is not null) agents.ToggleBoard(Board); }
    [ObservableProperty] public partial bool Showing { get; set; }
    public string Sign => Showing ? "−" : "+";
    partial void OnShowingChanged(bool value) => OnPropertyChanged(nameof(Sign));
}
