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
    readonly ProjectConfig project;
    readonly string _store;
    readonly string _reports;
    readonly string _artifacts, _mistakeLog;
    /// <summary>The project's repos that are here, as last looked at; looked at again on the pool at every start (WOR-0318).</summary>
    volatile List<string> _repos;
    int _reposLooking;

    /// <summary>The project's repos not on this machine, said until they are cloned from Setup (PRO-0008): an agent here
    /// can't work in them. Empty when none.</summary>
    public string MissingRepoText { get; }
    public bool HasMissingRepo => MissingRepoText.Length > 0;

    /// <summary>A project's agents, with the ones saved by earlier runs listed (newest first) to carry on.</summary>
    /// <summary>What starts every agent's claude here (WOR-0492); null: the real one. Set by <see cref="MainViewModel.AgentLauncher"/>.</summary>
    public IAgentLauncher? Launcher { get; set; }

    readonly IFileStore _fileStore;
    /// <summary>What the app reads of the process and the machine (WOR-0498, WOR-0509).</summary>
    internal DesktopSeams Services { get; }

    public AgentsViewModel(ProjectConfig project, IShellOpen shell, IFileStore fileStore, IMachineReadings readings, DesktopSeams services, IFileWatch? files = null)
    {
        Services = services;
        _fileStore = fileStore;
        _files = files ?? DiskFileWatch.Instance;
        this.project = project;
        Shell = shell;
        _readings = readings;
        _store = AgentStore.Folder(project.Id.Length > 0 ? project.Id : "default", instanceFolder: Services.InstanceFolder);
        _reports = ReportStore.FolderFor(project.Id, instanceFolder: Services.InstanceFolder);
        // worked out once, as the reports folder is (WOR-0318): each asks the disk whether the project's repo is there, and
        // two of them per agent start held the UI thread over a second when five QA stages started on a busy drive
        _artifacts = ArtifactStore.Folder(project.Id.Length > 0 ? project.Id : "default", instanceFolder: Services.InstanceFolder);
        _mistakeLog = MistakeLog.PathFor(project.Id, instanceFolder: Services.InstanceFolder);
        _repos = project.ExistingRepos();
        MissingRepoText = MissingRepos.Say(MissingRepos.Of(project, _fileStore));
        SelectedRepo = RepoChoices.FirstOrDefault();
        Agents.CollectionChanged += (_, _) => { Resort(); CountRunning(); RefreshWasRunning(); };
        lock (Open) Open.Add(new(this)); // the instance's cap counts every project's agents (WOR-0332)
        foreach (var r in AgentStore.List(_store, cache: _storeCache)) Add(new AgentViewModel(Services, r, _store, _fileStore), select: false);
        LoadWasRunning(); // WOR-0259: what was running when Darg last stopped, to restart
        // agents waiting to start when Darg last closed wait again, first asked first (WOR-0245)
        // once the agents cut off mid-turn have resumed (RefreshCards, as the boards are read), so they count; a project
        // with no boards has none to resume
        _pending.AddRange(Agents.Where(a => a.IsPending).OrderBy(a => a.Created));
        if (_pending.Count > 0) Dispatcher.UIThread.Post(() => { if (CardStillWorked is null) Fill(); }, DispatcherPriority.Background);
        Selected = Agents.FirstOrDefault();
        ReloadFlows();
        // older agents were named by cutting off their first message: give those a proper title
        foreach (var a in Agents.Where(a => a.CardId is null && a.Name.EndsWith('…')).ToList())
            if (a.Items.OfType<UserItem>().FirstOrDefault()?.Text is { } first) _ = Retitle(a, first);
        _follow = new(ReadStore, Follow, _ => { }); // a folder that won't read now is read again at its next change
        WatchStore();
    }

    // ---- The list follows the disk (AGE-0007): a pull (or anything else) adding, changing or deleting a record in the
    // store shows here, read off the UI thread once changes have stopped for a moment, and applied in place.

    /// <summary>How long the folder must be quiet before it's read again (a pull writes many files, a save two events).</summary>
    public static TimeSpan FollowAfter { get; set; } = TimeSpan.FromMilliseconds(400);
    IFileWatcher? _watch;
    readonly IFileWatch _files;
    DispatcherTimer? _followTimer;
    readonly BackgroundRead<(DateTime At, List<AgentRecord> Records)> _follow;
    /// <summary>Agents forgotten here, and when: a read of the folder begun before then still has them, and mustn't bring them back.</summary>
    readonly Dictionary<string, DateTime> _forgottenAt = [];

    (DateTime, List<AgentRecord>) ReadStore()
    {
        var at = DateTime.Now; // before the read: a save asked for after this may be missing from it
        return (at, AgentStore.List(_store, cache: _storeCache));
    }

    /// <summary>The records last read (WOR-0320): a turn's saves read nothing back, and another machine's change reads that file alone.</summary>
    readonly StoreCache _storeCache = new();

    void WatchStore()
    {
        try
        {
            Directory.CreateDirectory(_store);
            _watch?.Dispose();
            _watch = _files.Watch(_store, subfolders: true);
            _watch.Changed += Poke;
            _watch.Lost += () => Dispatcher.UIThread.Post(FollowSoon); // events lost: read it all again
        }
        catch (Exception) { _watch?.Dispose(); _watch = null; } // no folder to watch: the list is as read at start
    }

    /// <summary>A record's file, or an agent's whole folder, changed (not a preview, a conversation copy or a half-written save).</summary>
    void Poke(FileChange e)
    {
        if (!AgentStore.IsRecordChange(_store, e.Path)) return;
        StallWatch.Shared.Count("Watch.Agents");
        Dispatcher.UIThread.Post(FollowSoon);
    }

    void FollowSoon()
    {
        if (_closed) return;
        _followTimer ??= new DispatcherTimer(FollowAfter, DispatcherPriority.Background, (_, _) => { _followTimer!.Stop(); _ = FollowNow(); });
        _followTimer.Stop();
        _followTimer.Start();
    }

    /// <summary>Read the store and bring the list to it now (the watcher's debounce calls this; tests may too).</summary>
    public Task FollowNow() => _closed ? Task.CompletedTask : _follow.Run();

    /// <summary>Apply a read of the store: new records listed, records changed elsewhere loaded again in their place,
    /// deleted ones off the list. Agents live here are left as they are (<see cref="AgentViewModel.LiveHere"/>).</summary>
    void Follow((DateTime At, List<AgentRecord> Records) read)
    {
        if (_closed) return;
        using var timing = StallWatch.Shared.Section("Agents.Follow");
        foreach (var (id, _) in _forgottenAt.Where(kv => kv.Value < read.At).ToList()) _forgottenAt.Remove(id); // the read is past them
        var changes = StoreFollow.Diff(read.Records, Agents.Where(a => !a.Gone).Select(a => a.Listed()), read.At, _forgottenAt, Machines.This(env: Services.Environment, instanceFolder: Services.InstanceFolder));
        if (changes.None) return;
        // AGE-0006: one live here whose record now names another machine was taken over there: its session here ends
        foreach (var r in changes.TakenOver)
            if (Find(r.Id) is { } live)
            {
                Replace(live, r);
                Find(r.Id)?.NoteTakenOver();
            }
        // a file that's there but wouldn't read (a pull writing it now) isn't gone: its write brings another read
        foreach (var id in changes.Removed)
            if (Find(id) is { } a && !File.Exists(AgentStore.PathOf(_store, id))) Drop(a);
        foreach (var r in changes.Changed)
            if (Find(r.Id) is { } old) Replace(old, r);
        foreach (var r in changes.Added.OrderBy(r => r.Updated))
        {
            var agent = new AgentViewModel(Services, r, _store, _fileStore);
            agent.ArrivedFromDisk();
            Wire(agent);
            var at = Agents.TakeWhile(a => a.SavedUpdated > r.Updated).Count(); // newest first, as at start
            Agents.Insert(at, agent);
            if (agent.IsPending) { _pending.Add(agent); Fill(); } // asked for and waiting, as at start (WOR-0245)
            if (agent.CardId is not null) CardAgentChanged?.Invoke(agent);
        }
        AnyOutOfUsage = Agents.Any(a => a.CanContinueAfterReset);
        StoreFollowed?.Invoke(changes);
    }

    /// <summary>The list followed a change on disk (tests, and anything showing what's listed).</summary>
    public event Action<StoreChanges>? StoreFollowed;

    /// <summary>Its file went from under it (not forgotten here): off the list, as Forget does, with nothing left to delete.</summary>
    void Drop(AgentViewModel a)
    {
        a.Gone = true; // nothing writes it back now
        a.End();
        _running.Stopped(a.Id); // WOR-0259
        Agents.Remove(a);
        Fill();
        if (Selected == a) Selected = Agents.FirstOrDefault();
        if (Shown == a) Shown = Selected;
        Forgotten?.Invoke(a);
        if (a.CardId is { } cardOf) CleanWorktrees(cardOf, [a]);
    }

    /// <summary>Said when a card's worktree had to stay (WOR-0276), with why: the project puts it in the footer.</summary>
    public Action<string>? WorktreeNote { get; set; }

    /// <summary>A card is done or its agent forgotten (WOR-0276): remove its worktree if that is safe (<see cref="CardWorktree"/>),
    /// in the background. Not while an agent is live on the card, and not a branch the card shares with others (one it names).
    /// A worktree that stays is named in the footer with why; the branch is never deleted.</summary>
    void CleanWorktrees(string cardId, IEnumerable<AgentViewModel> agents)
    {
        if (Agents.Any(x => x.CardId == cardId && x.IsLiveOnCard)) return;
        var repos = agents.Select(x => x.Cwd).Concat(project.ExistingRepos()) // every repo of the project, as a card may be worked in any
            .Where(r => !string.IsNullOrEmpty(r) && Repo.IsGit(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (repos.Count == 0) return;
        Task.Run(() =>
        {
            var card = CardIndex.Find(_fileStore, project.Boards, cardId)?.Card;
            if (card is not null && CardBranch.Named(card) is not null) return; // a shared branch's worktree is for the next card
            var branch = card is null ? cardId.ToLowerInvariant() : CardBranch.Own(card);
            foreach (var repo in repos)
            {
                var r = CardWorktree.Remove(repo, branch, GitRunner.Default.Git);
                if (!r.Removed && r.Why.Length > 0) Dispatcher.UIThread.Post(() => WorktreeNote?.Invoke(r.Why));
            }
        });
    }

    /// <summary>Its record changed elsewhere: the same agent read again from it, in its place in the list, still shown if it was.</summary>
    void Replace(AgentViewModel old, AgentRecord r)
    {
        var fresh = new AgentViewModel(Services, r, _store, _fileStore) { Compose = old.Compose, Unseen = old.Unseen };
        fresh.KeepAttachments(old); // pictures waiting in the box stay too (WOR-0400)
        fresh.ArrivedFromDisk();
        Wire(fresh);
        old.Gone = true; // the old copy never saves over the new one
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

    /// <summary>Give an agent a short title (Haiku, else a guess from the words) and save it.</summary>
    async Task Retitle(AgentViewModel a, string firstMessage)
    {
        a.Name = await Task.Run(() => ChatTitle.Make(firstMessage, launcher: Launcher)); // Haiku's process starts off the UI thread
        a.Save();
    }

    public ObservableCollection<AgentViewModel> Agents { get; } = [];

    /// <summary>The project is leaving the app: end every agent and start none from now on (<see cref="AgentViewModel.Shut"/>).</summary>
    public void Close() => Dispose();
    public void Dispose()
    {
        _closed = true;
        // its agents at work stop counting against the instance's cap: another project's waiting ones may start (WOR-0332)
        if (OpenViews().FirstOrDefault() is { } other) Dispatcher.UIThread.Post(() => other.Fill());
        _watch?.Dispose();
        _followTimer?.Stop();
        _diskTimer?.Stop();
        _worktrees?.Dispose();
        _follow.Dispose();
        foreach (var a in Agents.ToList()) a.Shut();
    }
    bool _closed;

    /// <summary>The agents as the list shows them: <see cref="Agents"/> in its own order, or grouped by status.</summary>
    public ObservableCollection<AgentViewModel> Listed { get; } = [];

    /// <summary>Sort the list by status: waiting on you, then working, failed, done, saved. Otherwise newest first.</summary>
    [ObservableProperty] public partial bool SortByStatus { get; set; }
    partial void OnSortByStatusChanged(bool value) => Resort();

    /// <summary>Show only the agents waiting on the person (an open question or permission ask, WOR-0470). Off: the full list.</summary>
    [ObservableProperty] public partial bool NeedsYouOnly { get; set; }
    partial void OnNeedsYouOnlyChanged(bool value) => Resort();

    static int Rank(AgentViewModel a) => a.State switch
    {
        AgentState.NeedsYou => 0,
        AgentState.Starting or AgentState.Working => 1,
        AgentState.Pending => 2, // after the ones at work, before how others ended
        AgentState.Exited => 3,
        AgentState.Idle => a.TurnFailed ? 3 : 4,
        _ => 5, // saved
    };

    /// <summary>Set by the project: each card's board by card id (<c>BoardViewModel.CardBoards</c>).</summary>
    public Func<Dictionary<string, string>>? CardBoards { get; set; }
    /// <summary>Set by the project: a card as the boards were last read (<c>BoardViewModel.CardFromLastRead</c>), any thread.</summary>
    public Func<string, Card?>? CardFromLastRead { get; set; }
    Dictionary<string, string> _cardBoards = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The boards whose agents show; empty is all of them (the All tab lit).</summary>
    readonly HashSet<string> _shownBoards = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Tabs above the list (WOR-0150), as the board's: All, then a tab per board, lit for each showing.</summary>
    public ObservableCollection<AgentBoardTab> Tabs { get; } = [];
    public bool HasTabs => Tabs.Count > 2; // All and one board is no choice
    /// <summary>Set by the view as a tab is pressed: whether Ctrl was down.</summary>
    public bool TabCtrl { get; set; }

    /// <summary>All switched off from the dropdown (WOR-0270): no board's agents show.</summary>
    bool _noBoards;
    /// <summary>The per-board rows of the dropdown: <see cref="Tabs"/> without All.</summary>
    public ObservableCollection<AgentBoardTab> Choices { get; } = [];
    /// <summary>Every board's agents show (the All button lit).</summary>
    public bool ShowingAll => !_noBoards && _shownBoards.Count == 0;
    /// <summary>The dropdown's button: which boards show.</summary>
    public string BoardsText => _noBoards ? "Boards: none" : _shownBoards.Count == 0 ? "Boards: all"
        : Choices.Count(c => c.Showing) is var n && n == 1 ? "Boards: " + Choices.First(c => c.Showing).Name : $"Boards: {n} of {Choices.Count}";

    bool InShownBoards(AgentViewModel a)
    {
        if (_noBoards) return false;
        if (_shownBoards.Count == 0) return true;
        if (a.CardId is null) return false;
        if (!_cardBoards.ContainsKey(a.CardId) && CardBoards is not null) _cardBoards = CardBoards(); // a card made since
        return _cardBoards.TryGetValue(a.CardId, out var b) && _shownBoards.Contains(b);
    }

    /// <summary>A tab's click: plain shows only that board (All: every board); Ctrl adds it to those showing or takes it off.
    /// Taking off the last one goes back to All.</summary>
    public void PickBoard(string? board, bool additive)
    {
        _noBoards = false;
        if (board is null) _shownBoards.Clear();
        else if (!additive) { _shownBoards.Clear(); _shownBoards.Add(board); }
        else if (!_shownBoards.Remove(board)) _shownBoards.Add(board);
        SyncTabs();
        Resort();
    }

    /// <summary>All, outside the dropdown: everything showing goes to nothing, anything else to everything.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void ToggleAllBoards()
    {
        if (ShowingAll) _noBoards = true; else _noBoards = false;
        _shownBoards.Clear();
        SyncTabs();
        Resort();
    }

    /// <summary>A dropdown row's +/-: take the board out of view, or put it back.</summary>
    public void ToggleBoard(string board)
    {
        var all = Choices.Select(c => c.Board!).ToList();
        if (ShowingAll) { foreach (var b in all) if (!string.Equals(b, board, StringComparison.OrdinalIgnoreCase)) _shownBoards.Add(b); }
        else if (_noBoards) { _noBoards = false; _shownBoards.Clear(); _shownBoards.Add(board); }
        else if (!_shownBoards.Remove(board)) _shownBoards.Add(board);
        if (_shownBoards.Count == 0) _noBoards = true; // the last one taken off: none
        else if (all.All(b => _shownBoards.Contains(b))) _shownBoards.Clear(); // every one back: all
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

    /// <summary>Bring Listed into the wanted order by moving rows, so the selection and scroll stay put.</summary>
    void Resort()
    {
        var visible = Agents.Where(InShownBoards).Where(a => !NeedsYouOnly || a.State == AgentState.NeedsYou);
        var want = SortByStatus ? visible.OrderBy(Rank).ToList() : visible.ToList(); // OrderBy is stable: ties keep list order
        foreach (var gone in Listed.Where(a => !want.Contains(a)).ToList()) Listed.Remove(gone);
        for (var i = 0; i < want.Count; i++)
        {
            if (i < Listed.Count && Listed[i] == want[i]) continue;
            var at = Listed.IndexOf(want[i]);
            if (at < 0) Listed.Insert(i, want[i]); else Listed.Move(at, i);
        }
    }

    /// <summary>Bench, shared by every project: the chats started in this project are listed here too, under their own heading.</summary>
    [ObservableProperty] public partial MascotViewModel? Mascot { get; set; }
    /// <summary>The Bench chat open in this view (null while a project agent is).</summary>
    [ObservableProperty] public partial ChatEntry? BenchChat { get; set; }

    /// <summary>The agent in the right-hand pane: the project agent picked in the list, or the Bench chat
    /// picked under it. (Kept apart from Selected, which the project list owns: a Bench chat isn't in
    /// that list, so the list would clear it.)</summary>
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
        BenchChat = null; // picking one of this project's agents leaves the Bench chat
        Shown = value;
    }

    partial void OnShownChanged(AgentViewModel? value)
    {
        if (value is not null) value.Unseen = false;
    }

    /// <summary>Forget an agent: off the list and its saved file gone (Claude Code's own history stays).</summary>
    [RelayCommand]
    void Forget(AgentViewModel? a)
    {
        if (a is null) return;
        a.Gone = true; // its session's end, which arrives after this, mustn't save it back
        a.End();
        _running.Stopped(a.Id); // WOR-0259: not running now
        _forgottenAt[a.Id] = DateTime.Now; // a read of the store already under way still has it (AGE-0007)
        AgentStore.Delete(_store, a.Id);
        Agents.Remove(a);
        ClearQaWorktrees(a);
        Fill(); // a pending one forgotten leaves the line; one at work forgotten makes room
        AnyOutOfUsage = Agents.Any(x => x.CanContinueAfterReset);
        if (Selected == a) Selected = Agents.FirstOrDefault();
        if (Shown == a) Shown = Selected;
        Forgotten?.Invoke(a);
        WorktreesAfterForget(a); // WOR-0275: the card's worktree goes once no agent is on it
    }

    /// <summary>A QA agent's worktrees stayed (WOR-0277): uncommitted files or commits on no branch. The sentence names them.</summary>
    public event Action<string>? QaWorktreesKept;
    /// <summary>The cleanup of QA worktrees has run (the tests wait on it).</summary>
    public event Action<string>? QaWorktreesCleared;

    /// <summary>A QA agent is gone: its worktrees under <see cref="QaWorktrees.FolderFor"/> go, off the UI thread, except
    /// those with uncommitted work or commits on no branch, which stay and are named (<see cref="QaWorktreesKept"/>).</summary>
    void ClearQaWorktrees(AgentViewModel a)
    {
        if (a.Purpose != AgentPurposes.Qa || a.CardId is null || string.IsNullOrEmpty(a.Cwd)) return;
        var (repo, id) = (a.Cwd, a.Id);
        Task.Run(() =>
        {
            try { return QaWorktrees.Clear(repo, id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return QaWorktrees.Outcome.None; }
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (t.Result.Kept.Count > 0) QaWorktreesKept?.Invoke(string.Join(" ", t.Result.Kept));
            QaWorktreesCleared?.Invoke(id);
        }), TaskScheduler.Default);
    }

    /// <summary>Forget a Fettle chat from the list under this project's agents (as Fettle's own Forget does).</summary>
    [RelayCommand]
    void ForgetChat(ChatEntry? c)
    {
        if (c is not null) Mascot?.ForgetChat(c.Id);
    }

    partial void OnMascotChanged(MascotViewModel? oldValue, MascotViewModel? newValue)
    {
        if (oldValue is not null) { oldValue.ChatForgotten -= LetGo; oldValue.ChatReloaded -= ShowReloaded; }
        if (newValue is not null) { newValue.ChatForgotten += LetGo; newValue.ChatReloaded += ShowReloaded; }
    }

    /// <summary>A Fettle chat was read again from its record changed on disk (AGE-0007): shown here, the new copy shows.</summary>
    void ShowReloaded(AgentViewModel fresh)
    {
        if (Shown is { } shown && shown.Id == fresh.Id && shown != fresh) Shown = fresh;
    }

    /// <summary>A Fettle chat was forgotten (from here or Fettle's box): stop showing it.</summary>
    void LetGo(string id)
    {
        if (Shown?.Id != id) return;
        BenchChat = null;
        Shown = null;
        Selected = Agents.FirstOrDefault();
    }

    /// <summary>An agent was forgotten (it's off the list): a card it was on is free again.</summary>
    public event Action<AgentViewModel>? Forgotten;

    /// <summary>Close every agent here that's open but idle (not working, not waiting on the person, and not waiting on a
    /// background task, which closing would end: WOR-0255).</summary>
    [RelayCommand]
    void CloseIdle()
    {
        foreach (var a in Agents.Where(a => a.State == AgentState.Idle && !a.InBackground).ToList()) a.CloseSession();
    }

    /// <summary>What a saved or resting agent is sent by Continue all saved (WOR-0273).</summary>
    public const string ContinueMessage = "Carry on with what you were doing where you left off: check what you had already done before going on.";

    /// <summary>Whether Continue all saved would send this agent a message: a saved or resting one (its session closed) that
    /// isn't finished, failed, out of usage, waiting to start or another machine's.</summary>
    bool CanContinue(AgentViewModel a) =>
        a.State == AgentState.Saved && !a.Gone && !a.OnOtherMachine && !a.LimitHit && a.ContinueAt is null
        && !a.EndedInError && !IsFinished(a);

    /// <summary>Continue all saved (WOR-0273): send every saved or resting agent here a message so its session resumes and it
    /// carries on. A saved agent's resume starts a claude process like a new agent does, so (WOR-0457) only as many as the
    /// project's cap and the instance's leave room for resume now; the rest wait in the cap's line (Pending, first asked
    /// first, saved as the saved agents they are) and resume by themselves as agents at work stop. Without this, a press
    /// with many saved agents started every one at once.</summary>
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

    /// <summary>How many agents Continue all saved would send a message to; the button reads it and is off at 0.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ContinueSavedText))] [NotifyCanExecuteChangedFor(nameof(ContinueSavedCommand))]
    public partial int ToContinue { get; set; }

    /// <summary>The Continue all saved button's label, with the count so it isn't taken for Continue all after reset.</summary>
    public string ContinueSavedText => ToContinue == 0 ? "▶ Continue all" : $"▶ Continue all ({ToContinue})";

    bool AnyToContinue() => ToContinue > 0;

    /// <summary>Forget every finished agent here: one whose turn ended well and is waiting, a saved one whose card is done, and
    /// every task agent that isn't running (<see cref="TaskOver"/>). Working, waiting on you, set to carry on after a usage
    /// reset and failed agents stay listed. Each goes as the × on it would (its file goes, Claude Code keeps its history).</summary>
    [RelayCommand]
    void ClearFinished()
    {
        foreach (var a in Agents.Where(IsFinished).ToList()) Forget(a);
    }

    /// <summary>Whether the agent has finished its work and is only sitting in the list.</summary>
    public bool IsFinished(AgentViewModel a) =>
        a.IsDone || (a.State == AgentState.Saved && a.CardDone && a.FinishedTurn)
        || (Replaced(a) && Stopped(a)) || TaskOver(a);

    /// <summary>A task agent that isn't running (WOR-0183): its turn ended, it was cut off mid-turn and isn't carrying on, or
    /// it never got past its prompt. Its card waiting on the person keeps nothing: the decision is on the card, answered
    /// there (a free-text answer starts a fresh card agent). Held only while Darg asks it for a missing decision.
    /// Not a work or rework agent cut off mid-turn (WOR-0221): until its card's place is known it may carry on
    /// (<see cref="ResumeCutOff"/>), and one cut off again on the turn Darg resumed it for stays listed, saved, for the person.</summary>
    bool TaskOver(AgentViewModel a) => IsTask(a) && Stopped(a) && !_held.Contains(a.Id) && !a.CutOff && !a.LeftCutOff;

    /// <summary>A card agent doing one task (work, rework, QA, improve): once it stops the task is over and the agent has
    /// no place in the list (WOR-0183, Philip 2026-11-22: once a task, QA, building or whatever, has finished, there
    /// shouldn't be an agent in the list). What it found is in the card and its reports.</summary>
    static bool IsTask(AgentViewModel a) =>
        a.CardId is not null && a.Purpose is AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa or AgentPurposes.Improve;

    /// <summary>Not running and with nothing to show: done with its turn, cut off partway or saved, and not at work, waiting
    /// on the person, set to carry on after a usage reset (all <see cref="AgentViewModel.IsLiveOnCard"/>) or failed.</summary>
    static bool Stopped(AgentViewModel a) =>
        a.State is AgentState.Idle or AgentState.Saved && !a.IsLiveOnCard && !a.EndedInError;

    /// <summary>Task agents kept while Darg waits on something from them (a decision it asked for).</summary>
    readonly HashSet<string> _held = [];

    /// <summary>Keep a task agent listed after it stops, until <see cref="Release"/>: its card landed in For Human
    /// Attention with no decision yet, and it is the one asked to write it.</summary>
    public void Hold(AgentViewModel a) => _held.Add(a.Id);

    /// <summary>Done waiting on the agent: it goes now if its task is over.</summary>
    public void Release(AgentViewModel? a)
    {
        if (a is null || !_held.Remove(a.Id)) return;
        if (Agents.Contains(a) && TaskOver(a)) Forget(a);
    }

    /// <summary>Whether a card agent's work has been taken over (WOR-0183): a newer work, rework or QA agent is on its card.
    /// What it did is in the card, its reports and the newer agent's prompt; it only clutters the list.</summary>
    public bool Replaced(AgentViewModel a) =>
        a.CardId is not null && a.Purpose is null or AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa or AgentPurposes.Improve
        && Agents.Any(b => b != a && b.CardId == a.CardId && b.Purpose is AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa && b.Created > a.Created);

    /// <summary>A new work, rework or QA agent has started on a card (WOR-0183): the older agents on it that have stopped
    /// (turn ended or cut off) leave the list; one still at work, waiting on the person or out of usage goes once its turn
    /// ends well, and a failed one stays.</summary>
    void ForgetReplacedBy(AgentViewModel newer)
    {
        foreach (var a in Agents.Where(a => a != newer && a.CardId == newer.CardId && a.Purpose is null or AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa or AgentPurposes.Improve).ToList())
        {
            if (Stopped(a)) Forget(a);
            else if (a.IsLiveOnCard) _goWhenFinished.Add(a.Id);
        }
    }

    // ---- Finished agent reports (WOR-0061): an agent that filed a report is forgotten once its turn ends well.

    /// <summary>Agents that go once their turn ends well: they filed a report, or their card reached done mid-turn.</summary>
    readonly HashSet<string> _goWhenFinished = [];

    /// <summary>The reports in the project's folder: every agent that wrote one is forgotten when it's finished, at once if it
    /// is already, else when its turn ends well (one that fails or asks something stays, for the person to see).
    /// A report that doesn't name its agent stands for the agents on its card that were started before it was written.
    /// A QA report (WOR-0088) forgets nobody: its agent stays for the person to talk to about what they find.</summary>
    public void Reported(IEnumerable<AgentReport> reports)
    {
        foreach (var r in reports.Where(r => !r.Qa))
            foreach (var a in Agents.Where(a => Wrote(a, r)).ToList())
            {
                _goWhenFinished.Add(a.Id);
                if (Finished(a)) Forget(a);
            }
    }

    // ---- A card reaching done (WOR-0131): its agents close and leave the list, so done cards don't keep them.

    /// <summary>A card has reached done (after its done report): every agent on it that has settled goes now, its session
    /// closed and off the list as the × does. One still at it (working, waiting on the person, or set to carry on after a
    /// usage reset; a QA or card agent that moved the card itself is mid-turn) goes once its turn ends well; if that turn
    /// fails it stays, for the person to see. Returns how many went now.</summary>
    public int CardFinished(string cardId)
    {
        var gone = 0;
        foreach (var a in Agents.Where(a => a.CardId == cardId).ToList())
        {
            if (a.IsLiveOnCard) { _goWhenFinished.Add(a.Id); continue; }
            Forget(a);
            gone++;
        }
        CleanWorktrees(cardId, []); // none left to forget it, or one that was already gone
        return gone;
    }

    /// <summary>The one-off clean-up (WOR-0131): every settled agent on a done card goes, as <see cref="CardFinished"/>
    /// does for each; ones still at it go when their turn ends. Returns how many went now.</summary>
    public int ClearDoneCards(IEnumerable<string> doneCardIds) =>
        doneCardIds.Distinct().Sum(CardFinished);

    static bool Wrote(AgentViewModel a, AgentReport r)
    {
        if (r.Agent.Length > 0) return a.Id == r.Agent;
        if (r.Card.Length == 0 || a.CardId != r.Card) return false;
        try { return a.Created <= File.GetCreationTime(r.File); } // not the write time: marking it read rewrites the file
        catch (IOException) { return false; }
    }

    /// <summary>Done with its turn, well: idle and not failed, or saved after a turn that ended normally.</summary>
    static bool Finished(AgentViewModel a) => a.IsDone || (a.State == AgentState.Saved && a.FinishedTurn);

    /// <summary>The queue that started a card, by card id (set by the project from its queues), for the token ledger (WOR-0249).</summary>
    public Func<string, string?>? QueueOf { get; set; }

    /// <summary>True while an agent here has run out of usage and isn't yet set to carry on.</summary>
    [ObservableProperty] public partial bool AnyOutOfUsage { get; set; }

    /// <summary>Continue all after reset: every agent here that ran out of usage carries on when its limit resets.</summary>
    [RelayCommand]
    void ContinueAll()
    {
        foreach (var a in Agents.Where(a => a.CanContinueAfterReset).ToList()) a.ContinueAfterReset();
    }

    /// <summary>How the list's Edit buttons and its agents' pictures open files (given by the root, WOR-0496).</summary>
    public IShellOpen Shell { get; }

    void Add(AgentViewModel agent, bool select)
    {
        agent.Shell = Shell;
        using (StallWatch.Shared.Section("Agents.Wire")) Wire(agent);
        using var listing = StallWatch.Shared.Section("Agents.List"); // the list and its view taking it in (WOR-0318)
        if (select) { Agents.Insert(0, agent); Selected = agent; }
        else Agents.Add(agent);
    }

    /// <summary>Hook an agent up to the list: its store, its card, and what its changes set off here.</summary>
    void Wire(AgentViewModel agent)
    {
        agent.Shell = Shell;
        agent.StoreFolder ??= _store;
        agent.McpArgs ??= McpLaunch;
        agent.Launcher ??= Launcher;
        agent.MistakeLogFile ??= _mistakeLog; // found once (WOR-0318: PathFor asks the disk where the project's repo is)
        agent.ProjectName ??= project.Name;
        agent.ProjectId ??= project.Id;
        agent.QueueOf ??= card => QueueOf?.Invoke(card); // read as each turn ends, for the token ledger (WOR-0249)
        // read as a turn stops on the usage limit: the project's auto-continue (WOR-0271), or a queue's card (WOR-0284)
        agent.AutoContinue ??= () => project.AutoContinue == true || agent.CardId is { } card && QueueOf?.Invoke(card) is not null;
        agent.WaitInLine ??= a => { if (!_pending.Contains(a)) _pending.Add(a); Fill(); }; // WOR-0458: a resume at a reset waits for room too
        if (agent.CardId is not null) agent.CardBranchOf ??= () => CardBranchOf(agent);
        agent.CardDone = IsCardDone(agent.CardId);
        agent.OpenCard = id => OpenCard?.Invoke(id) == true;
        NoteRunning(agent); // WOR-0259: kept on disk while it runs, so a crash leaves a record of it
        agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentViewModel.State) or nameof(AgentViewModel.Background) or nameof(AgentViewModel.SessionId))
            {
                NoteRunning(agent);
                RefreshWasRunning();
            }
            if (e.PropertyName == nameof(AgentViewModel.CanContinueAfterReset)) AnyOutOfUsage = Agents.Any(a => a.CanContinueAfterReset);
            if (e.PropertyName is nameof(AgentViewModel.CardDone) or nameof(AgentViewModel.CanContinueAfterReset)) CountRunning(); // what Continue all saved counts
            if (e.PropertyName is nameof(AgentViewModel.State) or nameof(AgentViewModel.TurnFailed) && (SortByStatus || NeedsYouOnly)) Resort();
            if (e.PropertyName is nameof(AgentViewModel.State) or nameof(AgentViewModel.TurnFailed) or nameof(AgentViewModel.Background) && agent.CardId is not null) CardAgentChanged?.Invoke(agent);
            if (e.PropertyName != nameof(AgentViewModel.State)) return;
            // it filed a report, or its card reached done, and its turn has now ended well: it goes (after this change has been handled)
            if (_goWhenFinished.Contains(agent.Id) && Finished(agent) || TaskOver(agent)) Dispatcher.UIThread.Post(() => { if (Agents.Contains(agent) && (Finished(agent) && _goWhenFinished.Contains(agent.Id) || TaskOver(agent))) Forget(agent); });
            NeedingYou = Agents.Any(a => a.State == AgentState.NeedsYou);
            CountRunning();
            FillLater(); // one stopped: the next pending one starts (WOR-0245), once for a burst of changes (WOR-0322)
            if (agent.State == AgentState.NeedsYou) AgentNeedsYou?.Invoke(agent);
            // news from an agent that isn't the one open here stays marked in the list until it's looked at
            if (agent != Shown && agent.State is AgentState.NeedsYou or AgentState.Idle or AgentState.Exited) agent.Unseen = true;
        };
        agent.Notify += (what, detail) => Notify?.Invoke(agent, what, detail);
        agent.AsksSettled += () => AsksSettled?.Invoke(agent);
    }

    /// <summary>A card agent's branch (AGE-0008): the one its card names, else its own, in the repo it works in. Called off
    /// the UI thread (it reads the card); null when it isn't working in a git repo.</summary>
    CardBranchAt? CardBranchOf(AgentViewModel a)
    {
        if (a.CardId is not { } id || !Repo.IsGit(a.Cwd)) return null;
        // the boards' last read first (WOR-0325: this ran at every turn's end and read every board)
        var card = CardFromLastRead?.Invoke(id) ?? CardIndex.Find(_fileStore, project.Boards, id)?.Card;
        return new(a.Cwd, card is null ? id.ToLowerInvariant() : CardBranch.Of(card), project.GitHub, Services.Hub, Core.Projects.Commits.For(project, a.Cwd));
    }

    public void SaveAll() { foreach (var a in Agents) a.Save(); }

    /// <summary>The ids of the cards done on the project's boards, all of them (WOR-0153): set by the project, null: no board here.</summary>
    public Func<IReadOnlySet<string>>? DoneCardIds { get; set; }
    bool IsCardDone(string? cardId) => cardId is not null && DoneCardIds?.Invoke().Contains(cardId) == true;
    /// <summary>Shows a card on the board (WOR-0143); false when it isn't on the board shown.</summary>
    public Func<string, bool>? OpenCard { get; set; }

    /// <summary>Whether a card is still being worked: in its board's working or needs-more-work column (set by the project,
    /// <see cref="CutOffTurn.StillWorked"/>). Null: no boards, and a cut-off agent stays saved.</summary>
    public Func<string, bool>? CardStillWorked { get; set; }

    /// <summary>Work and rework agents Darg closed, crashed or updated on mid-turn (WOR-0221), once the boards are read: one
    /// whose card is still being worked and that no newer agent on the card has replaced resumes its own session with a
    /// carry-on message; one already resumed by Darg on that turn stays saved; the rest go as finished tasks (WOR-0183).</summary>
    void ResumeCutOff()
    {
        if (CardStillWorked is null || _closed) return;
        foreach (var a in Agents.Where(a => a.CutOff).ToList())
            a.SeeToCutOff(!Replaced(a) && CardStillWorked(a.CardId!));
    }

    /// <summary>Whether the boards have been read yet (set by the project): until they have, <see cref="RefreshCards"/> waits
    /// for the read's own call rather than read every board on the UI thread (WOR-0227).</summary>
    public Func<bool>? BoardsRead { get; set; }

    /// <summary>Re-read every card agent's card after the boards change (a card moved to Done shows on its agent). Called as
    /// each read of the boards lands (WOR-0227), and answered from that read: it reads no file. An agent it forgets only
    /// redraws the board's tiles, so this isn't run again inside itself.</summary>
    public void RefreshCards()
    {
        if (BoardsRead?.Invoke() == false) return;
        using var timing = StallWatch.Shared.Section("Agents.RefreshCards");
        if (CardBoards is not null) { _cardBoards = CardBoards(); SyncTabs(); Resort(); }
        var done = DoneCardIds?.Invoke(); // every board's, not only the one shown: an agent's card may be on another (WOR-0153)
        foreach (var a in Agents) if (a.CardId is not null) a.CardDone = done?.Contains(a.CardId) == true;
        ResumeCutOff();
        Fill(); // after the resumes: they are at work, and count against the cap (WOR-0245)
        // a task agent that isn't running has finished its task, ended or cut off: it leaves the list (a failed one stays)
        foreach (var a in Agents.Where(TaskOver).ToList()) Forget(a);
    }
    [ObservableProperty] public partial AgentViewModel? Selected { get; set; }
    [ObservableProperty] public partial string NewPrompt { get; set; } = "";
    /// <summary>What the Flows tab's box holds: the task to run a flow on, or what a new flow is for (WOR-0097).</summary>
    [ObservableProperty] public partial string FlowTask { get; set; } = "";
    /// <summary>Asked to show the Agents section, so a started flow can be watched there.</summary>
    public Action? ShowAgents { get; set; }
    /// <summary>Where a new agent from the box starts: the project's first repo unless another is picked.</summary>
    public string Folder => SelectedRepo?.Path ?? project.WorkingFolder(home: Services.Home);
    /// <summary>The project's repos, for the box's folder picker (shown when there's more than one).</summary>
    public IReadOnlyList<RepoChoice> RepoChoices => _repoChoices ??= project.ExistingRepos().Select(r => new RepoChoice(r)).ToList();
    IReadOnlyList<RepoChoice>? _repoChoices;
    public bool HasRepoChoice => RepoChoices.Count > 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Folder))] public partial RepoChoice? SelectedRepo { get; set; }
    /// <summary>True while any agent here waits on the person (shown on the project's tab).</summary>
    [ObservableProperty] public partial bool NeedingYou { get; set; }
    /// <summary>How many agents here are starting or at work (WOR-0164), shown quietly on the rail's Agents icon.
    /// One waiting on the person isn't counted: it has the "!" instead.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AnyRunning))] public partial int RunningCount { get; set; }
    public bool AnyRunning => RunningCount > 0;
    void CountRunning()
    {
        RunningCount = Running();
        ToContinue = Agents.Count(CanContinue);
    }
    /// <summary>The project's agents at work: starting (a model being picked too) or mid-turn. What its cap counts (WOR-0245).</summary>
    int Running() => Agents.Count(a => a.Working);

    // ---- The project's cap (WOR-0245, AgentCap): agents asked for past it wait here, first asked first started.
    // The instance's cap (WOR-0332, AgentCap.InstanceMax) is over every project's: Fill fills every open project's line together.
    readonly List<AgentViewModel> _pending = [];
    static bool _filling;
    /// <summary>Every project's agents view not yet closed (weakly held: a closed window must be collectable, LeakTests).</summary>
    static readonly List<WeakReference<AgentsViewModel>> Open = [];

    static List<AgentsViewModel> OpenViews()
    {
        lock (Open)
        {
            Open.RemoveAll(w => !w.TryGetTarget(out var v) || v._closed);
            return [.. Open.Select(w => w.TryGetTarget(out var v) ? v : null).OfType<AgentsViewModel>()];
        }
    }

    /// <summary>Agents at work across every open project: what the instance's cap counts.</summary>
    public static int RunningEverywhere() => OpenViews().Sum(v => v.Running());

    /// <summary>The agents waiting to start, in the order they will.</summary>
    public IReadOnlyList<AgentViewModel> Pending => _pending.Where(a => a.IsPending).ToList();

    /// <summary>Whether one of this project's waiting agents waits on the instance's cap alone (its own cap and the drive and
    /// memory would let it start): then a new agent of another project queues behind it, first asked first.</summary>
    bool HeldByInstance() => !_diskHold && !_memHold && _pending.Any(a => a.IsPending)
        && AgentCap.Free(project.MaxAgents, Running()) > 0;

    /// <summary>Start pending agents while there is room under their project's cap and the instance's (all of them with
    /// neither), first asked first across every project, and tell the rest their place in line and what holds them. Run
    /// whenever an agent's state changes (<see cref="FillLater"/>), one is forgotten, a project closes, or a cap changes. The
    /// drive's free space is the last reading (WOR-0322: reading it held the UI thread up to 150 ms on every agent's state
    /// change), read afresh only by the timer (<paramref name="readDisk"/>), on starting an agent, or here when nothing has
    /// read it yet; the memory charge is one cheap call, read every time.</summary>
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
            // each project's line as far as its own cap and holds let it go, merged first asked first, as far as the instance's lets it
            var room = views.SelectMany(v => v._pending.Take(v._diskHold || v._memHold ? 0 : AgentCap.Free(v.project.MaxAgents, v.Running()))
                    .Select((a, i) => (View: v, Agent: a, Place: i)))
                .OrderBy(x => x.Agent.Created).ThenBy(x => x.Place)
                .Take(AgentCap.Free(AgentCap.InstanceMax, views.Sum(v => v.Running())))
                .ToList();
            foreach (var (view, next, _) in room)
            {
                view._pending.Remove(next);
                next.Go(); // starting from here, so it counts as at work at once
            }
            var everywhere = views.Sum(v => v.Running());
            foreach (var v in views) v.TellPlaces(everywhere);
        }
        finally { _filling = false; }
    }

    /// <summary>Each waiting agent's place in its project's line and its activity line: what holds it (the drive, memory, the
    /// project's cap, else the instance's).</summary>
    void TellPlaces(int everywhere)
    {
        var running = Running();
        var free = AgentCap.Free(project.MaxAgents, running);
        for (var i = 0; i < _pending.Count; i++)
        {
            _pending[i].PendingPlace = i + 1;
            _pending[i].Activity = _diskHold && _disk is { } d ? DiskSpace.Why(d.Drive, d.Free)
                : _memHold && _mem is { } m ? MemoryCharge.Why(m)
                : i >= free || AgentCap.Of(AgentCap.InstanceMax) is null ? AgentCap.Why(project.MaxAgents, running)
                : AgentCap.WhyInstance(everywhere);
        }
    }

    bool _fillPosted;

    /// <summary><see cref="Fill"/> once after whatever else this dispatcher turn holds (WOR-0322): ten agents changing state
    /// together fill the line once.</summary>
    void FillLater()
    {
        if (_fillPosted || _closed) return;
        _fillPosted = true;
        Dispatcher.UIThread.Post(() => { _fillPosted = false; Fill(); });
    }

    // ---- Free space (WOR-0278, DiskSpace): the drive of the project's folder or Darg's data under 20 GB warns, under 5 GB holds
    // new agents like a reached cap. Looked at on starting an agent and every DiskSpace.Every, which also starts held ones.
    (string Drive, long Free)? _disk;
    bool _diskHold;
    bool _diskRead;
    DispatcherTimer? _diskTimer;
    /// <summary>How many times free space was looked at (CheckDisk; WOR-0322: a burst of state changes looks none).</summary>
    public int DiskChecks { get; private set; }

    // ---- Memory (WOR-0294, MemoryCharge): the machine's commit charge over its threshold holds new agents, read with the disk.
    readonly IMachineReadings _readings;
    double? _mem;
    bool _memHold;

    void CheckMemory()
    {
        _mem = _readings.CommitPercent();
        _memHold = MemoryCharge.Holds(_mem);
    }

    /// <summary>The footer's warning for the drive, empty when there is room.</summary>
    [ObservableProperty] public partial string DiskLine { get; set; } = "";

    void CheckDisk()
    {
        // WOR-0279: a free-space read held the UI thread 95 s over 24 stalls on 2026-12-04 (Fill runs on every agent state change);
        // read off it, and when the drive is slow to answer keep what was last read
        DiskChecks++;
        _diskRead = true;
        // the folders are found on the pool too: WorkingFolder and ProjectData.Root each ask the disk whether a folder exists,
        // which held the UI thread for most of a second with ten turns ending at once on a busy drive (WOR-0318), and the
        // first reading waits on the pool as every later one does: its UiIo.Within still held the UI 150 ms a time, 34 times
        // over on a drive at 100% (WOR-0339). Until it lands nothing is held; WatchDisk asks for it as the project opens.
        ReadDiskLater(() => DiskPaths(project));
        ShowDisk();
    }

    /// <summary>The folders whose drives are looked at, worked out on the pool (<see cref="ReadDiskLater"/>), never the UI
    /// thread. Tests replace it with a slow one (WOR-0339).</summary>
    Func<ProjectConfig, string[]> DiskPaths => Services.DiskPaths ?? (p => [p.WorkingFolder(Services.Home), ProjectData.Root(p.Id, Services.InstanceFolder)]);

    void ShowDisk()
    {
        _diskHold = DiskSpace.Holds(_disk?.Free);
        DiskLine = _disk is { } d ? DiskSpace.Line(d.Drive, d.Free) : "";
    }

    bool _diskReading;

    /// <summary>Read free space on the pool (one read at a time) and take it in on the UI thread; a hold it lifts lets the
    /// waiting agents start (WOR-0318). What is asked meanwhile is answered from the reading before.</summary>
    void ReadDiskLater(Func<string[]> paths)
    {
        if (_diskReading) return;
        _diskReading = true;
        _ = Task.Run(() => { try { return DiskSpace.Lowest(paths(), _readings); } catch (Exception) { return null; } })
            .ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _diskReading = false;
                if (_closed) return;
                var held = _diskHold;
                if (t.Result is { } read) _disk = read;
                ShowDisk();
                if (held != _diskHold) Fill();
            }), TaskScheduler.Default);
    }

    /// <summary>Start looking at free space on a timer (called as the project opens).</summary>
    public void WatchDisk()
    {
        CheckDisk();
        _diskTimer ??= new DispatcherTimer(DiskSpace.Every, DispatcherPriority.Background, (_, _) => Fill(readDisk: true));
        _diskTimer.Start();
    }

    /// <summary>The project's cap was changed (Setup, or the API's max-agents): raised or taken off, waiting agents start now.</summary>
    public void CapChanged() => Fill();

    /// <summary>The project's auto-continue was switched (WOR-0271): switched on, every agent here already stopped on the usage
    /// limit and not yet waiting for the reset is set to carry on, as its Continue after reset would; switched off, those
    /// already waiting go on waiting (each has its own Cancel), and only limits hit from now wait for the person.</summary>
    public void AutoContinueChanged()
    {
        if (project.AutoContinue != true) return;
        foreach (var a in Agents.Where(a => a.CanContinueAfterReset && !a.OnOtherMachine).ToList()) a.ContinueAfterReset();
    }
    public event Action<AgentViewModel>? AgentNeedsYou;
    /// <summary>Something the person needs to hear about (a question, a permission ask, or the end of a long turn;
    /// see <see cref="Decisions"/>): (agent, what happened, detail).</summary>
    public event Action<AgentViewModel, string, string>? Notify;
    public event Action<AgentViewModel>? AsksSettled;
    /// <summary>A card's agent changed state (WOR-0214: the board's split by state regroups its card).</summary>
    public event Action<AgentViewModel>? CardAgentChanged;
    public AgentViewModel? Find(string id) => Agents.FirstOrDefault(a => a.Id == id);
    /// <summary>The agent a card decision's answer goes to (WOR-0124): the one that asked, if listed, else the card's newest
    /// with a session to carry on; null when there is none (a new card agent takes it).</summary>
    public AgentViewModel? AskerOf(string cardId, string? agentId) =>
        (agentId is { } id ? Find(id) : null) ?? Agents.Where(a => a.CardId == cardId && a.SessionId is not null).MaxBy(a => a.Created);
    /// <summary>The leaving check's view of this project's agents (LEA-0004): each one live on this machine that leaving
    /// would cut short (<see cref="AgentViewModel.Leaving"/>), with the card and repo it is on, in list order.</summary>
    public List<LeavingAgent> LeavingAgents() => [.. Agents.Select(a => a.Leaving()).OfType<LeavingAgent>()];

    /// <summary>The leaving check's wait step (LEA-0004): holds while any of this project's agents is mid-turn, up to
    /// <paramref name="limit"/> (default <see cref="LeavingWait.Limit"/>), reading them on the UI thread.</summary>
    public Task<LeavingWaitResult> WaitForTurns(TimeSpan? limit = null, CancellationToken stop = default,
        Action<IReadOnlyList<LeavingAgent>>? changed = null) => LeavingWait.Run(LeavingAgents, limit, stop, changed);

    /// <summary>The newest agent started on a card that hasn't ended.</summary>
    public AgentViewModel? ForCard(string cardId) =>
        Agents.FirstOrDefault(a => a.CardId == cardId && a.IsLiveOnCard);
    /// <summary>A QA agent (Run QA) is at work on the card, or waiting on the person: one that has finished its turn
    /// doesn't count, so Run QA is offered again (WOR-0110).</summary>
    public bool QaRunningFor(string cardId) =>
        Agents.Any(a => a.CardId == cardId && a.Purpose == AgentPurposes.Qa && a.State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending);

    /// <summary>The flows this project can run: the shared ones (the flows folder in the instance's synced/) and its own, read again on Reload.</summary>
    public ObservableCollection<Flow> Flows { get; } = [];
    [ObservableProperty] public partial Flow? SelectedFlow { get; set; }

    /// <summary>The project id its flows are read under (<see cref="FlowStore.ForProject"/>).</summary>
    public string FlowProject => project.Id.Length > 0 ? project.Id : "default";

    public void ReloadFlows()
    {
        List<Flow> read = [];
        try { read = FlowStore.ForProject(FlowProject, _fileStore, Services.InstanceFolder); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
        ShowFlows(read);
    }

    /// <summary>Shows flows already read (PER-0007: a change in the synced flows folder, read off the UI thread), keeping the
    /// picked one when it is still there.</summary>
    public void ShowFlows(IEnumerable<Flow> flows)
    {
        var keep = SelectedFlow?.Name;
        Flows.Clear();
        foreach (var f in flows) Flows.Add(f);
        SelectedFlow = Flows.FirstOrDefault(f => f.Name == keep) ?? Flows.FirstOrDefault();
    }

    /// <summary>The flow generator (WOR-0077): an agent writes a new flow from what's typed in the box (or asks what it's for).
    /// <paramref name="which"/> is the kind and where it goes: "basic project", "art shared" and so on.</summary>
    [RelayCommand]
    void NewFlow(string? which)
    {
        var words = (which ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        GenerateFlow(words.Contains("art") ? FlowKind.Art : FlowKind.Basic, words.Contains("shared"), FlowTask);
        FlowTask = "";
        ShowAgents?.Invoke();
    }

    /// <summary>Start the agent that writes a new flow; the Flow list reads the folders again when its turn ends.</summary>
    public AgentViewModel GenerateFlow(FlowKind kind, bool shared, string description)
    {
        var sharedFolder = FlowStore.Folder(instanceFolder: Services.InstanceFolder);
        var own = FlowStore.ProjectFolder(FlowProject, instanceFolder: Services.InstanceFolder);
        try { Directory.CreateDirectory(shared ? sharedFolder : own); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        List<string> others = [sharedFolder, .. Directory.Exists(own) ? [own] : Array.Empty<string>()];
        List<ToolConfig> tools = [];
        try { tools = InstanceConfig.Load(folder: Services.InstanceFolder).ToolsOrDefaults(); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
        var prompt = FlowGenerator.Prompt(project.Name, kind, description, shared ? sharedFolder : own, shared, others, tools);
        var what = (kind == FlowKind.Art ? "art flow" : "flow") + (shared ? " for all projects" : "");
        var a = Start(prompt, Folder, name: description.Trim().Length > 0 ? $"New {what}: {ChatTitle.Guess(description)}" : $"New {what}",
            dirs: others);
        a.TurnEnded += _ => Dispatcher.UIThread.Post(ReloadFlows);
        return a;
    }

    /// <summary>A plan's planner (WOR-0176): the newest agent started to draft or keep that plan file, if still listed.</summary>
    public AgentViewModel? PlannerFor(string file) =>
        Agents.Where(a => a.Purpose == AgentPurposes.Plan && string.Equals(a.Plan, file, StringComparison.OrdinalIgnoreCase)).MaxBy(a => a.Created);

    /// <summary>The plan files planners are drafting or keeping: names a new plan mustn't take, though not on disk yet.</summary>
    public IEnumerable<string> PlanFiles => Agents.Where(a => a.Purpose == AgentPurposes.Plan && a.Plan is not null).Select(a => a.Plan!);

    /// <summary>Start a planner on a plan file (purpose plan; its model picked by its profile rules, kind plan).</summary>
    public AgentViewModel StartPlanner(string prompt, string file, string name, string idea, IReadOnlyList<string> dirs)
    {
        var a = Start(prompt, Folder, name: name, job: new AgentJob(JobKinds.Plan, idea), dirs: dirs, purpose: AgentPurposes.Plan);
        a.Plan = file;
        a.Save();
        return a;
    }

    /// <summary>List the planner chat a plan names (its <c>planner:</c> session, WOR-0199) when none listed has the plan: a
    /// fresh instance's agents know nothing of it, but Claude Code still has the conversation, so a message resumes it.
    /// Given the args a planner starts with (artifacts, the other repos, the plan and board folders). Null once closed.</summary>
    public AgentViewModel? AdoptPlanner(string file, string sessionId, string name, IReadOnlyList<string> dirs)
    {
        if (_closed) return null;
        var id = NewId();
        var folder = project.WorkingFolder(home: Services.Home);
        var now = DateTime.Now;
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

    /// <summary>Open the flows folder to add or edit one (each is a markdown file), and read them again: the picked
    /// flow's folder (this project's own, or the shared one).</summary>
    [RelayCommand]
    void EditFlows()
    {
        ReloadFlows();
        var folder = SelectedFlow?.File is { } f ? Path.GetDirectoryName(f) ?? FlowStore.Folder(instanceFolder: Services.InstanceFolder) : FlowStore.Folder(instanceFolder: Services.InstanceFolder);
        Shell.Open(folder);
    }

    /// <summary>Open profiles.md (written with the starter set if there isn't one) to change which model and
    /// effort new agents start on. It's read again for every new agent, so there's nothing to reload.</summary>
    [RelayCommand]
    void EditProfiles()
    {
        ModelProfiles.Load(instanceFolder: Services.InstanceFolder);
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

    /// <summary>Run a flow on a task: each stage an agent named for the task and its role ("WOR-0023 … · QA"), started when the one
    /// before it hands on.</summary>
    /// <param name="job">The task's job (a card's type and labels); each stage's agent picks its profile by it and its role.</param>
    public FlowRun RunFlow(Flow flow, string task, string name, string? cwd = null, string? cardId = null, AgentJob? job = null)
    {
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
        });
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
        NewAgentStarted?.Invoke(); // the popup box closes (WOR-0240)
    }
    /// <summary>Raised when the new-agent box starts an agent, so its popup closes.</summary>
    public event Action? NewAgentStarted;

    /// <param name="job">What it's for, which picks its model profile; a chat with the prompt when not given.</param>
    /// <param name="id">The agent's id, when its prompt has to name it (a card agent's report does); a new one otherwise.</param>
    /// <param name="dirs">More folders it may work in (--add-dir), beyond the project's repos.</param>
    public AgentViewModel Start(string prompt, string? cwd = null, string? cardId = null, string? name = null, AgentJob? job = null, string? id = null,
        IReadOnlyList<string>? dirs = null, string? purpose = null)
    {
        using var timing = StallWatch.Shared.Section("Agents.Start");
        id ??= NewId();
        job ??= new AgentJob(JobKinds.Chat, prompt);
        if (_closed)
        {
            // asked by work still queued when the project closed: an agent that never starts, listed nowhere
            var gate = new TaskCompletionSource<ProfilePick?>();
            var never = new AgentViewModel(Services, _fileStore, project.WorkingFolder(home: Services.Home), prompt, cardId, name ?? ChatTitle.Guess(prompt), id: id, profile: ProfilePicking.Of(gate.Task)) { Purpose = purpose };
            never.Shut();
            gate.SetResult(null);
            return never;
        }
        // off the UI thread: reading profiles.md, and Haiku's pick, whose process start and prompt write are
        // synchronous (one per card when several start at once, WOR-0076)
        // what the agent does with the job (a card's QA or rework agent reads the same card text as its worker, WOR-0263)
        var forJob = job with { Project = job.Project ?? project.Id, Purpose = job.Purpose ?? purpose, FavourSonnet = project.FavourSonnet == true };
        var pick = StallWatch.Shared.Section("Agents.Pick");
        var profile = ModelProfiles.StartPick(forJob, () => ModelProfiles.Load(Services.InstanceFolder), launcher: Launcher);
        pick.Dispose();
        var folder = string.IsNullOrWhiteSpace(cwd) ? project.WorkingFolder(home: Services.Home) : cwd;
        // the project's cap reached, or others already waiting: it waits its turn (WOR-0245)
        using (StallWatch.Shared.Section("Agents.Checks")) { CheckDisk(); CheckMemory(); }
        var wait = _diskHold || _memHold || AgentCap.MustWait(project.MaxAgents, Running(), _pending.Count(a => a.IsPending))
            || AgentCap.InstanceFull(RunningEverywhere()) || OpenViews().Any(v => v != this && v.HeldByInstance()); // WOR-0332
        List<string> args;
        Task<IReadOnlyList<string>?> prepared;
        using (StallWatch.Shared.Section("Agents.Args"))
        {
            args = [.. ArtifactArgs(id, out var folders), .. RepoArgs(folder), .. (dirs ?? []).SelectMany(d => new[] { "--add-dir", d })];
            // WOR-0318: its folders made and its MCP flags worked out on the pool (McpServers reads ~/.claude.json, every repo's
            // .mcp.json and the plugins, and writes the project's file), awaited before its session starts, not on the UI thread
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
        // named, so its time shows in stalls.log (WOR-0342: up to 300 ms of Agents.Start was in none, each Forget's
        // AgentStore.Delete waiting up to UiIo.Wait for its folder on a busy drive, which it no longer does: WOR-0373)
        if (cardId is not null && purpose is AgentPurposes.Work or AgentPurposes.Rework or AgentPurposes.Qa)
            using (StallWatch.Shared.Section("Agents.ForgetReplaced")) ForgetReplacedBy(agent);
        agent.Save();
        if (name is null) _ = Retitle(agent, prompt); // a card's agent is already named for the card
        return agent;
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..10];

    /// <summary>The MCP servers ticked on this project's Context page, as flags (WOR-0208): read when each session starts.</summary>
    IReadOnlyList<string> McpLaunch() => McpServers.LaunchArgs(project, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment));

    /// <summary><see cref="McpLaunch"/> on the pool for a new agent's first session (WOR-0318); null: ask again as it starts.</summary>
    IReadOnlyList<string>? McpPrepared()
    {
        try { return McpLaunch(); } catch (Exception) { return null; }
    }

    /// <summary>The project's other repos, so an agent started in one can work in the rest (Site and Workspace).
    /// Kept in its saved args like the artifacts folder.</summary>
    List<string> RepoArgs(string cwd)
    {
        // from the repos as last looked at, and looked at again off the UI thread for the next start (WOR-0318)
        if (Interlocked.Exchange(ref _reposLooking, 1) == 0)
            _ = Task.Run(() => { try { _repos = project.ExistingRepos(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); } finally { _reposLooking = 0; } });
        try { return ProjectConfig.OthersOf(_repos, cwd).SelectMany(r => new[] { "--add-dir", r }).ToList(); }
        catch (Exception) { return []; }
    }

    /// <summary>Every agent gets a folder for its artifacts (local HTML pages it can show and hear back
    /// from) and is told how to use it. Kept in its saved args, so a resumed session has them too.</summary>
    List<string> ArtifactArgs(string agentId) => ArtifactArgs(agentId, out _);

    /// <param name="made">The folders and the log being made on the pool: a new agent's session waits for it (WOR-0318).</param>
    List<string> ArtifactArgs(string agentId, out Task made)
    {
        made = Task.CompletedTask;
        try
        {
            var dir = Path.Combine(_artifacts, FileNames.Safe(agentId)); // ArtifactStore.AgentPath, from the folder found once
            var logPath = _mistakeLog;
            var reportsFolder = _reports;
            var projectName = project.Name;
            // the three folders and the log are made off the UI thread (WOR-0279: one CreateDirectory held it 29 s on a busy drive),
            // and not waited for here (WOR-0318: up to 150 ms a start, more when ten start at once and the pool is busy): the
            // paths are known, and the agent's session starts once they are made
            made = Task.Run(() =>
            {
                try { Directory.CreateDirectory(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                // the mistake log has a folder of its own: --add-dir so the agent can append without a prompt
                try { MistakeLog.Ensure(logPath, projectName, _fileStore); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // no log; artifacts still work
                // so is the reports folder: a card agent files its report there when it's done (WOR-0061)
                try { Directory.CreateDirectory(reportsFolder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            });
            // DAR-0008: every agent, chats and flow stages too, keeps git off .darg and out of the main checkout
            var git = " " + FettleRules.DargIsDargs + " " + FettleRules.MainCheckout + " " + AgentShell.Briefing; // WOR-0313: the shell it has
            return ["--add-dir", dir, "--add-dir", Path.GetDirectoryName(logPath)!, "--add-dir", reportsFolder, "--append-system-prompt",
                ArtifactStore.Briefing(dir) + " " + MistakeLog.Briefing(logPath) + " " + Decisions.Briefing + git];
        }
        catch (Exception) { return []; } // no folder, no artifacts; the agent still runs
    }

    /// <summary>The prompt for working on a card: the card itself, where its file is, and the house rules.</summary>
    /// <param name="alongside">Other agents at work in the same folder: cards started in the same batch and
    /// agents already busy there.</param>
    /// <param name="repo">The folder, when it is a git repository: then the agent is told which branch to work on
    /// (<see cref="CardBranch"/>) and how to decide on, and use, a worktree of its own.</param>
    /// <param name="finish">What to do when the work is finished (<see cref="ReportStore.Rules"/>: QA or done and a report);
    /// null: move the card to done.</param>
    /// <param name="projectId">The project's id, for the follow-up cards it makes with the API's new-card (<see cref="FollowUpCards"/>); null: none asked for.</param>
    /// <param name="blockers">Lines naming the cards it waits on, their columns and newest reports (<see cref="BlockedStart.PromptLines"/>).</param>
    public static string CardPrompt(string projectName, Card card, string file, IReadOnlyList<string>? alongside = null, string? repo = null, string? commits = null,
        string? finish = null, IReadOnlyList<string>? blockers = null, IReadOnlyList<string>? plan = null, string? projectId = null)
    {
        var lines = new List<string> { $"Work on this card from the {projectName} board.", "", $"{card.Id}: {card.Title}" };
        if (card.IsBug) lines.Add("Type: Bug. First check it still happens (if it doesn't, see CNR below). Find the cause before changing anything, and add a test that fails without the fix where one can be written.");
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
                  "and move its id into that column in board.json's order. Leave the card where it is while work is left."));
        // WOR-0303: what it leaves undone becomes backlog cards, named in its report (or, in a flow, its last message)
        if (projectId is not null) lines.Add(FollowUpCards.Rules(projectId, card.Id));
        // WOR-0248: a card that can't start yet for a reason that isn't a card is marked blocked by its agent, and Darg does the rest
        lines.Add(CardWait.Rules(file));
        if (commits is not null) lines.Add(commits + " This is Darg's rule for that folder and wins over any general one.");
        if (alongside is { Count: > 0 })
        {
            lines.Add("");
            lines.Add($"Other agents are working on {string.Join(", ", alongside)} in the same folder at the same time. " +
                      "Change only what this card needs, expect files you didn't touch to change under you, " +
                      "and stage and commit only the files you changed yourself.");
        }
        // every card gets a branch of its own (or the one it names), alone or not
        if (repo is not null) lines.AddRange(CardBranch.Rules(card, repo, alongside is { Count: > 0 }));
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>Pending (WOR-0245): asked for, but waiting to start under its project's cap (<see cref="AgentCap"/>).</summary>
public enum AgentState { Starting, Working, NeedsYou, Idle, Exited, Saved, Pending }

/// <summary>One agent and its transcript. Session events arrive on a reader thread and are applied on
/// the UI thread.</summary>
public partial class AgentViewModel : ObservableObject, IPictureTarget
{
    /// <summary>What the app reads of the process and the machine (WOR-0509).</summary>
    internal DesktopSeams Services { get; }

    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };
    readonly Dictionary<string, ToolItem> _tools = [];
    AgentSession? _session;

    public ObservableCollection<TranscriptItem> Items { get; } = [];
    public string Id { get; private init; } = Guid.NewGuid().ToString("N")[..10];
    /// <summary>The board card this agent was started on, if any.</summary>
    public string? CardId { get; private set; }
    public bool HasCard => !string.IsNullOrEmpty(CardId);
    public string CardLabel => $"↗ {CardId}";

    /// <summary>Its card was renumbered (MER-0007; the merge-safe boards plan's second Question: at once, and tell the agent):
    /// it is on <paramref name="r"/>'s new id from now, saved so, with a note in its transcript; one running here (mid-turn,
    /// asking, or waiting on a background task) is sent <paramref name="message"/> as well, which it reads at its next turn.</summary>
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
    /// <summary>Set by the agents list: shows the card; false when it isn't on the board shown.</summary>
    public Func<string, bool>? OpenCard { get; set; }
    [RelayCommand]
    void ShowCard()
    {
        if (CardId is not { } id) return;
        if (OpenCard?.Invoke(id) != true) Activity = $"{id} isn't on the board shown now.";
    }
    /// <summary>What it was started for (<see cref="AgentPurposes"/>); null for one saved before agents had one.</summary>
    public string? Purpose { get; init; }
    /// <summary>A question, a permission ask, or the end of a long turn (<see cref="Decisions"/>, WOR-0078).</summary>
    public event Action<string, string>? Notify;
    /// <summary>Every question and permission ask has been answered, so the notifications for them are stale (WOR-0094).</summary>
    public event Action? AsksSettled;
    /// <summary>The flow this agent is a stage of, while this run of Darg lasts.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(InFlow))] public partial FlowRun? Flow { get; set; }
    public bool InFlow => Flow is not null;
    /// <summary>A turn has ended (true: with an error), or the session has (Exited): what a flow waits on.</summary>
    public event Action<bool>? TurnEnded;
    [ObservableProperty] public partial string Name { get; set; }
    public string Cwd { get; }
    /// <summary>Claude Code's id for the conversation: what --resume takes.
    /// Raises PropertyChanged, so the record of running agents (WOR-0259) has a fresh session's id.</summary>
    public string? SessionId { get; private set => SetProperty(ref field, value); }
    /// <summary>Where this agent is saved (set by its owner); null: not saved.</summary>
    public string? StoreFolder { get; set; }
    /// <summary>Where it's saved now, asked on every save (a Fettle chat's follows the project it joins, AGE-0003): a
    /// folder other than <see cref="StoreFolder"/> becomes it, and the record in the old one goes. Null: StoreFolder stands.</summary>
    public Func<AgentViewModel, string>? StoreOf { get; set; }
    /// <summary>Its arguments made afresh for each session it starts (a Fettle chat's, from this machine's projects as they
    /// are now, AGE-0003), in place of the ones it was made or saved with. Null: those stand.</summary>
    public Func<List<string>>? FreshArgs { get; set; }
    /// <summary>For a Bench chat: the project it belongs to.</summary>
    public string? Project { get; set; }
    /// <summary>For a planner (WOR-0176): the plan file it drafts and keeps, so the Design page shows its chat beside it.</summary>
    public string? Plan { get; set; }
    /// <summary>The project whose list it's in (set by that list); a Fettle chat goes by <see cref="Project"/>.</summary>
    public string? ProjectId { get; set; }
    /// <summary>The queue that started a card, by card id (set by the list that owns it), asked as each turn ends.</summary>
    public Func<string, string?>? QueueOf { get; set; }

    /// <summary>What a turn used goes into the token ledger (WOR-0249), filed under who used it, for the usage bar's breakdown.</summary>
    void NoteTokens(TurnFinished f)
    {
        if (f.Used.Count == 0) return;
        TokenLedger.Shared.Add(new TokenEntry
        {
            At = DateTimeOffset.Now, Project = ProjectId ?? Project ?? "", ProjectName = ProjectName, Agent = Id, AgentName = Name,
            Kind = Purpose ?? (Wrap is not null ? "fettle" : AgentPurposes.Chat), Card = CardId,
            Queue = CardId is { } card ? QueueOf?.Invoke(card) : null, Models = [.. f.Used],
        });
    }
    /// <summary>Before a resume: the token totals its process will carry on from, read off the UI thread by
    /// <see cref="BringIn"/> (WOR-0249). Null: not read yet, so <see cref="Begin"/> reads them.</summary>
    IReadOnlyList<ModelTokens>? _resumeTokens;
    /// <summary>The last session ended, still exiting: a clean exit writes the conversation's <c>cost-state</c> line, which
    /// the next resume carries its token totals on from, so the resume reads it only once that's done (WOR-0249).</summary>
    Task _ending = Task.CompletedTask;
    readonly List<string> _args;
    DateTime _created = DateTime.Now;
    public DateTime Created => _created;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateLine), nameof(IsQuiet), nameof(Working), nameof(NeedsYou), nameof(Open), nameof(IsDone), nameof(IsFailed), nameof(IsPending), nameof(InBackground))]
    public partial AgentState State { get; set; }
    /// <summary>Waiting to start under its project's cap (WOR-0245): asked for, but no session yet.</summary>
    public bool IsPending => State == AgentState.Pending;
    /// <summary>Its place among the project's pending agents, from 1 (set by the project as the line moves); 0: not pending.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText))] public partial int PendingPlace { get; set; }
    /// <summary>Darg closed its idle process to free memory (WOR-0209): listed and resumable, not finished.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText))] public partial bool Resting { get; set; }

    partial void OnStateChanged(AgentState value) => ArmIdle();

    /// <summary>The session's background tasks still running (WOR-0255: a Bash run in the background, a Monitor on a detached
    /// job), as Claude Code last listed them; empty once they end or the session does. While any runs the agent isn't done
    /// though its turn has ended: Claude Code starts a turn by itself when one ends, so its process is kept (no idle close)
    /// and a card agent keeps its card.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(IsDone), nameof(InBackground))]
    public partial IReadOnlyList<string> Background { get; set; } = [];

    /// <summary>Between turns, waiting on a background task of its own (WOR-0255).</summary>
    public bool InBackground => State == AgentState.Idle && Background.Count > 0;

    partial void OnBackgroundChanged(IReadOnlyList<string> value) => ArmIdle(); // the last ended: idle from now

    DispatcherTimer? _idleTimer;

    /// <summary>An agent that sits idle gives its claude process (about 0.5 GB, plus its MCP servers) back after
    /// <see cref="IdleClose.Limit"/> (WOR-0209); a message then resumes the session as one saved by a restart is.</summary>
    void ArmIdle()
    {
        _idleFrom = DateTime.UtcNow;
        StartIdleTimer(IdleClose.Limit);
    }

    /// <summary>When the agent was last seen go quiet (the timer was armed): a changed limit counts from here.</summary>
    DateTime _idleFrom;

    /// <summary>The idle limit changed (Settings, the API, or a synced settings.json, WOR-0291): an agent already idle takes
    /// the new one counted from when it went idle, so a shorter limit it has already sat past closes it at once.</summary>
    public void IdleLimitChanged()
    {
        var limit = IdleClose.Limit;
        var left = limit - (DateTime.UtcNow - _idleFrom);
        StartIdleTimer(limit <= TimeSpan.Zero ? limit : left < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : left);
    }

    void StartIdleTimer(TimeSpan limit)
    {
        _idleTimer?.Stop();
        if (State != AgentState.Idle || _session is null || limit <= TimeSpan.Zero || Background.Count > 0) return;
        _idleTimer ??= new DispatcherTimer(DispatcherPriority.Background);
        _idleTimer.Interval = limit;
        _idleTimer.Tick -= IdleTick;
        _idleTimer.Tick += IdleTick;
        _idleTimer.Start();
    }

    void IdleTick(object? sender, EventArgs e)
    {
        _idleTimer?.Stop();
        // only a quiet one: no ask pending, not waiting out a usage limit (State is Idle then too), and not while
        // the person has a message half typed (Fettle's live chat): look again after another interval
        if (State != AgentState.Idle || _session is null || LimitHit || ContinueAt is not null
            || Items.OfType<IPending>().Any(p => p.Pending) || Background.Count > 0) return;
        if (Compose.Length > 0) { ArmIdle(); return; }
        if (CloseSession("Darg (idle)")) Resting = true;
    }

    /// <summary>The last turn ended in an error: shown as failed rather than done.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(IsDone), nameof(IsFailed))] public partial bool TurnFailed { get; set; }
    /// <summary>Tool calls in the turn under way: the progress shown while it works.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateLine))] public partial int Steps { get; set; }
    /// <summary>One line on what it's doing now, what it asks, or how its turn ended.</summary>
    [ObservableProperty] public partial string Activity { get; set; } = "";
    /// <summary>It finished, failed or asked something since it was last open (set by the list that owns it).</summary>
    [ObservableProperty] public partial bool Unseen { get; set; }
    [ObservableProperty] public partial string Compose { get; set; } = "";
    [ObservableProperty] public partial string Model { get; set; } = "";

    // Model, effort and permission mode, changeable mid-chat. A running session is told at once (it takes
    // effect from its next turn); a saved one starts with them when it resumes. Only what the person picked
    // is saved: a mode the session reports (their default, or one the agent switched to) shows but isn't kept.
    /// <summary>The models, the first naming what "default" is here: from the settings Claude Code reads, then
    /// from what a session started on the default reports.</summary>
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

    /// <summary>A pick made by hand: kept, and told to a running session. False when the session said so (nothing to tell it).</summary>
    bool Picked(ref string? field, AgentChoice? value, Action<AgentSession> tell)
    {
        if (_fromSession || value is null) return false;
        field = value.Value == AgentChoices.Default ? null : value.Value;
        _handPicked = true;
        if (_session is not null) tell(_session);
        Save();
        return true;
    }

    // Optimise tokens (WOR-0159): what the session runs on, which is _model and _effort lowered while the
    // header's toggle is on (a pick made by hand isn't). _model and _effort stay what it was given, so turning
    // the toggle off puts it back.
    bool _modelByHand, _effortByHand;
    string? _runModel, _runEffort, _defaultModel;

    (string? Model, string? Effort) Running() => TokenSaver.Running(_model, _effort, _defaultModel, _modelByHand, _effortByHand);

    /// <summary>The Optimise tokens toggle changed: a running session switches from its next turn, with a line in the
    /// transcript saying so; one not running picks it up when it starts.</summary>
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

    /// <summary>Say in the model picker what "default" is, keeping the pick as it was.</summary>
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

    /// <summary><see cref="NameDefaultModel"/> from the folder's kept answer, or once it is read on the pool when there is
    /// none yet (WOR-0342): a folder's first agent read its settings files on the UI thread. <see cref="Begin"/> also takes
    /// it from its <see cref="Launch"/>, so Optimise tokens knows it before a session starts.</summary>
    void NameDefaultModelSoon(string cwd)
    {
        if (AgentChoices.TryDefaultModelKept(cwd, Services.Environment, out var kept)) { NameDefaultModel(kept); return; }
        Task.Run(() => AgentChoices.DefaultModelKept(cwd, environment: Services.Environment)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } model) Dispatcher.UIThread.Post(() => { if (_defaultModel is null) NameDefaultModel(model); });
        }, TaskScheduler.Default);
    }

    /// <summary>Show what the session reports without sending it back as a change.</summary>
    void ShowMode(string mode)
    {
        _fromSession = true;
        ModeChoice = AgentChoices.Find(AgentChoices.Modes, mode);
        _fromSession = false;
    }

    /// <summary>How the session is paid for: "on your subscription", or which API key it uses.</summary>
    [ObservableProperty] public partial string Billing { get; set; } = "";
    bool OnSubscription { get; set; } = true;
    public bool Working => State is AgentState.Working or AgentState.Starting;
    public bool NeedsYou => State == AgentState.NeedsYou;
    /// <summary>True while a Claude process runs for this agent (what Close ends).</summary>
    public bool Open => _session is not null;
    /// <summary>Its turn ended well and it waits for the next message (not on a background task of its own, WOR-0255).</summary>
    public bool IsDone => State == AgentState.Idle && !TurnFailed && Background.Count == 0;
    /// <summary>Whether the agent still has a claim on its card: at work, waiting on the person, or waiting out a usage limit.
    /// One that has finished its turn, failed, or is only a saved session (closed, resumable) doesn't, so the card
    /// can be worked on, sent back or sent to QA again.</summary>
    public bool IsLiveOnCard => State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending || ((LimitHit || ContinueAt is not null) && State is AgentState.Idle or AgentState.Saved)
        || InBackground // its turn ended but a background task will start the next (WOR-0255)
        || RunningElsewhere || _foreignPending is not null; // at work, or waiting to start, on another machine (AGE-0006)
    /// <summary>What leaving this machine now would cut short (LEA-0004), as the leaving check reads it: mid-turn or starting,
    /// waiting on the person, set to carry on after a usage reset, waiting to start under the cap, or waiting on a
    /// background task of its own; null for one that is done, failed, saved, or another machine's (AGE-0006).</summary>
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
    /// <summary>Its turn ended in an error, or its session died or never started.</summary>
    public bool IsFailed => (State == AgentState.Idle && TurnFailed) || State == AgentState.Exited;
    public string StateText => State switch
    {
        AgentState.Starting => "starting",
        AgentState.Working => Steps switch { 0 => "working", 1 => "working · 1 step", _ => $"working · {Steps} steps" },
        AgentState.NeedsYou => "needs you",
        AgentState.Pending => AgentCap.State(PendingPlace),
        AgentState.Saved when RunningOn is { } on => on, // AGE-0006
        AgentState.Saved when _foreignPending is not null => $"waiting to start on {OtherMachine}",
        AgentState.Idle or AgentState.Saved when ContinueAt is { } at => $"out of usage · carries on {When(at)}" + (OtherMachine is { } there ? $" on {there}" : ""),
        AgentState.Idle when LimitHit => "out of usage",
        AgentState.Idle when Background.Count > 0 => Background.Count == 1 ? $"waiting on {Background[0]}" : $"waiting on {Background.Count} background tasks",
        AgentState.Idle => TurnFailed ? "stopped with an error" : "done",
        AgentState.Saved when CardDone && FinishedTurn => "Complete, pending removal",
        AgentState.Saved when Resting => "resting · send to carry on",
        AgentState.Saved => "saved · send to carry on", _ => "ended",
    };

    /// <summary>Its card is done (in Completed or the board's last column). Set by the project as boards load.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText))] public partial bool CardDone { get; set; }

    /// <summary>Its last turn ended normally ("Turn done" is the transcript's last line), so it wasn't stopped partway.
    /// A close after that turn (Darg closing a QA agent that's done, Close, Close idle) doesn't change how it ended
    /// (WOR-0153: it hid the turn's end, so a QA agent that passed its card was never forgotten); a close mid-turn does.</summary>
    public bool FinishedTurn =>
        Items.LastOrDefault(i => !(i is NoteItem { Bad: false } c && ClosedAfterTurn(c.Text))) is NoteItem { Bad: false } n
        && n.Text.StartsWith("Turn done", StringComparison.Ordinal);

    /// <summary>Its last turn ended in an error, or its session died or never started: what the person is left to see.
    /// A saved one reads it from its transcript (an error note last, or just before that turn's "Turn done"), since a
    /// restored agent doesn't keep <see cref="TurnFailed"/>. One cut off mid-turn (a crash, an update) didn't fail:
    /// its transcript just stops (WOR-0183).</summary>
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

    /// <summary>The note <see cref="CloseSession"/> leaves when it closes a session that wasn't mid-turn.</summary>
    static bool ClosedAfterTurn(string note) =>
        note.StartsWith("Session closed", StringComparison.Ordinal) && note.EndsWith(ClosedTail, StringComparison.Ordinal)
        && !note.EndsWith(" mid-turn" + ClosedTail, StringComparison.Ordinal);

    // WOR-0466: the phase of the turn under way (starting Claude, picking a model, thinking, writing, a tool's name), how long
    // it has lasted, and a calm warning once Claude has sent nothing for QuietAfter. A one-second timer runs only while it works.
    /// <summary>How long Claude may send nothing before the line says so. 45 s: a guess, longer than a normal model's first token.</summary>
    public static TimeSpan QuietAfter { get; set; } = TimeSpan.FromSeconds(45);
    string _phase = "";
    DateTime _phaseSince, _lastOutput; // set by SetPhase before anything reads them
    /// <summary>The clock the phase seconds and the quiet warning read, and that makes the one-second timer (a test gives it a fake).</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;
    DateTime Now => Clock.GetUtcNow().UtcDateTime;

    void SetPhase(string phase)
    {
        _phase = phase;
        _phaseSince = _lastOutput = Now;
        PhaseClock.Start(this); // ticks once a second, on the thread that set the phase (the UI's), until the phase clears
        RefreshPhase();
    }

    /// <summary>One tick of <see cref="PhaseClock"/>: false once the turn is over and the clock may let go of it.</summary>
    internal bool PhaseTick()
    {
        if (State is not (AgentState.Starting or AgentState.Working)) { ClearPhase(); return false; }
        RefreshPhase();
        return true;
    }

    void ClearPhase()
    {
        _phase = "";
        PhaseClock.Stop(this);
        RefreshPhase();
    }

    void RefreshPhase() { OnPropertyChanged(nameof(StateLine)); OnPropertyChanged(nameof(IsQuiet)); }

    /// <summary>Claude has sent nothing for <see cref="QuietAfter"/> while this works.</summary>
    public bool IsQuiet => _phase.Length > 0 && State is AgentState.Starting or AgentState.Working && Now - _lastOutput >= QuietAfter;

    /// <summary><see cref="StateText"/> with the phase and its seconds while it works ("Bash 12 s · 3 steps"), and "no reply for 45 s" once quiet.</summary>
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

    /// <summary>A turn starts: progress counts from nothing again.</summary>
    void TurnBegins(string what)
    {
        MarkTurnStarted(); // AGE-0006: saved below, so the other machine lists it running here
        Steps = 0;
        TurnFailed = false;
        Activity = what;
        // any message, the person's or the one sent at the reset, ends the wait: a new limit starts a new one
        _continuing = _carryingOn;
        _carryingOn = false;
        _rejected = null;
        StopWaiting();
        LimitHit = false;
        Save();
    }

    // ---- Out of usage: carry on when the limit resets (WOR-0031). Darg keeps the time and sends the
    // message itself, so nothing of Claude's runs while it waits.

    /// <summary>The last turn stopped because the usage limit was hit.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(CanContinueAfterReset))] public partial bool LimitHit { get; set; }
    /// <summary>When it will carry on by itself (the limit's reset and a minute); null: not waiting.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(WaitingForReset), nameof(CanContinueAfterReset), nameof(LimitLine))]
    public partial DateTimeOffset? ContinueAt { get; set; }
    /// <summary>When the limit that stopped the last turn resets (null if Claude didn't say).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LimitLine))] public partial DateTimeOffset? LimitResets { get; set; }
    public bool WaitingForReset => ContinueAt is not null;
    public bool CanContinueAfterReset => LimitHit && ContinueAt is null;
    public string LimitLine => ContinueAt is { } at ? $"Out of usage. Carries on by itself {When(at)}."
        : LimitResets is { } r ? $"Out of usage until {When(r)}." : "Out of usage; Claude didn't say when it resets.";
    /// <summary>What the agent is sent when the limit has reset.</summary>
    public const string CarryOnMessage = "Your usage limit has reset. Carry on with what you were doing where you left off.";

    /// <summary>What a work or rework agent cut off mid-turn is sent when Darg opens again (WOR-0221).</summary>
    public const string CutOffMessage = "Darg closed while you were mid-turn (a crash, a close or an update), so your last turn was cut off. "
        + "Carry on with what you were doing where you left off: check what you had already done before going on.";
    /// <summary>The line its transcript gets, saying why it carries on by itself.</summary>
    public const string CutOffNote = "Cut off mid-turn when Darg last closed: resuming its session to carry on.";

    /// <summary>How often an agent waiting for the reset looks at the clock (tests shorten it).</summary>
    public static TimeSpan ResetTick { get; set; } = TimeSpan.FromSeconds(20);
    /// <summary>The clock that tick reads, set by a test to pass the reset when it has seen the wait (WOR-0398: a reset a
    /// few seconds off in real time left a window a loaded machine could skip, the test never seeing the agent wait).</summary>
    public static Func<DateTimeOffset> ResetClock { get; set; } = () => DateTimeOffset.Now;
    /// <summary>Whether it carries on by itself after a usage limit (set by the list that owns it): its project has
    /// auto-continue on (WOR-0271), or a queue started its card (WOR-0284: a queue runs unattended, as a flow does). Asked
    /// when a turn stops on the limit: true, it waits for the reset and carries on without Continue after reset being pressed.</summary>
    public Func<bool>? AutoContinue { get; set; }

    UsageLimited? _rejected;          // a rate_limit_event this turn that said the limit is hit
    bool _carryingOn, _continuing;    // the next turn / this turn was sent at the reset (so a new limit re-arms by itself)
    DispatcherTimer? _waitTimer;

    /// <summary>Continue after reset: wait for the limit to reset, then send the agent a message to carry on.</summary>
    [RelayCommand]
    public void ContinueAfterReset()
    {
        if (CanContinueAfterReset) WaitFor(UsageLimit.ContinueAt(LimitResets, null, DateTimeOffset.Now));
    }

    /// <summary>Don't carry on by itself after all.</summary>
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
        // a tick every 20s against the clock rather than one long timer: a PC that sleeps through the
        // reset still carries on soon after it wakes
        _waitTimer ??= new DispatcherTimer(ResetTick, DispatcherPriority.Background, (_, _) => CheckWait());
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
        if (ContinueAt is not { } at || ResetClock() < at) return;
        if (OnOtherMachine) { _waitTimer?.Stop(); return; } // only the machine its record names carries it on (AGE-0006)
        StopWaiting();
        if (Working || NeedsYou) return; // it's been given something else to do meanwhile
        _carryingOn = true;
        // WOR-0458: a saved agent's resume starts a claude process, so it waits in the cap's line as a new agent does; many
        // reset together and would otherwise all start at once
        if (WaitInLine is not { } line) Say("↻ Carry on (the usage limit has reset)", CarryOnMessage);
        else if (SayWhenFree("↻ Carry on (the usage limit has reset)", CarryOnMessage)) line(this); // false: it was sent as Say would
    }

    /// <summary>Set by the list that owns it: puts a resume that must wait for room into the cap's line (WOR-0458).</summary>
    public Action<AgentViewModel>? WaitInLine { get; set; }

    /// <summary>A time, said as the person reads a clock: "at 6:21pm", "tomorrow 5am", "Thu 20 Nov 5:01pm".</summary>
    public static string When(DateTimeOffset t)
    {
        var local = t.ToLocalTime().DateTime;
        var clock = local.ToString(local.Minute == 0 ? "htt" : "h:mmtt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
        var days = (local.Date - DateTime.Today).Days;
        return days switch { 0 => $"at {clock}", 1 => $"tomorrow {clock}", _ => $"{local:ddd d MMM} {clock}" };
    }

    /// <param name="shown">What the transcript shows for the first message, when what's sent carries more
    /// (Bench sends a line of context ahead of the person's words).</param>
    /// <param name="profile">The model profile for its job, still being picked (WOR-0034): the first message goes once
    /// it is in, on that profile's model and effort (while Haiku picks, the session is already starting, WOR-0233).
    /// Null: start now on the person's own settings.</param>
    /// <param name="spare">WOR-0235: offered the folder and full arguments its first session would start with, gives back a
    /// session already started with exactly those (a spare, Fettle's), or null to start one as ever.</param>
    /// <param name="argsLater">Its arguments, made on the pool before its first session starts (WOR-0342: a Fettle chat's
    /// look at every project's folders and write its briefing file), in place of <paramref name="args"/>.</param>
    public AgentViewModel(DesktopSeams services, IFileStore fileStore, string cwd, string prompt, string? cardId = null, string? name = null, IEnumerable<string>? args = null, string? shown = null, string? id = null,
        ProfilePicking? profile = null, Func<IReadOnlyList<string>>? mcp = null, Func<string, AgentSession?>? spare = null,
        bool pending = false, Task<IReadOnlyList<string>?>? prepared = null, Func<IEnumerable<string>>? argsLater = null, IAgentLauncher? launcher = null)
    {
        Services = services;
        FileStore = fileStore;
        Launcher = launcher; // before the first session starts: a rule's pick starts it from this constructor, ahead of Wire
        if (id is not null) Id = id;
        // its first session's disk work starts on the pool now, so Begin finds it done (WOR-0318, WOR-0342)
        _args = args?.ToList() ?? [];
        // named in parts (WOR-0391: one Agents.New held the UI a second under load, Begin 5 ms of it, and nothing said where)
        using (StallWatch.Shared.Section("Agent.Prepare"))
            _prepared = PrepareLaunch(services, cwd, prepared, mcp, argsLater, [.. _args], spare is not null, noHooks: false);
        if (pending) { _slot = new(TaskCreationOptions.RunContinuationsAsynchronously); PendingMessage = prompt; State = AgentState.Pending; }
        McpArgs = mcp;
        _takeSpare = spare;
        _firstClock = new AgentTimings(Id); // from now, so the model pick counts in its first turn (WOR-0206)
        Cwd = cwd;
        CardId = cardId;
        using (StallWatch.Shared.Section("Agent.Model"))
        {
            NameDefaultModelSoon(cwd); // no settings file read here (WOR-0318, WOR-0342)
            _mode = AgentChoices.NewAgentMode; // saved with it, so a resume stays in Auto too
            ShowMode(_mode);
        }
        var visible = shown ?? prompt;
        Name = name ?? (visible.Length > 40 ? visible[..40].TrimEnd() + "…" : visible);
        using (StallWatch.Shared.Section("Agent.FirstItem")) Items.Add(new UserItem(visible, FileStore));
        using var starting = StallWatch.Shared.Section("Agent.Starting");
        if (profile is null && _slot is null) Begin(prompt, resume: false);
        else _ = StartOnProfile(profile ?? ProfilePicking.Of(Task.FromResult<ProfilePick?>(null)), prompt);
    }

    // ---- Pending (WOR-0245): its project had as many agents at work as its cap allows when it was asked for. It waits,
    // its model picked meanwhile, until the project lets it go (Go) as others stop; its first message is saved with it,
    // so a restart keeps it waiting in its place.

    TaskCompletionSource? _slot;   // completed when it may start; null: it was never held, or has been let go
    /// <summary>The first message it will be sent once it starts; null: not pending.</summary>
    public string? PendingMessage { get; private set; }

    /// <summary>The project lets it start (a slot came free, or Start now was pressed). It shows as starting at once, so
    /// the project counts it as at work before its session is up.</summary>
    public void Go()
    {
        if (_slot is not { } slot) return;
        _slot = null;
        PendingPlace = 0;
        if (State == AgentState.Pending) { State = AgentState.Starting; Activity = "Starting…"; SetPhase("starting Claude"); }
        slot.TrySetResult();
        if (_heldResume is { } held) { _heldResume = null; Resume(held); } // End clears it, so a forgotten one never resumes (_ended is also true of one idle-closed)
    }

    /// <summary>Start now: the person starts a pending agent past the cap.</summary>
    [RelayCommand]
    void StartNow() => Go();

    /// <summary>Wait for <see cref="Go"/>. False: it was ended meanwhile (forgotten, or its project closed).</summary>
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

    /// <summary>A pending agent loaded from an earlier run: it waits again, then sends what it was to start with.</summary>
    async Task WaitAgain(string message)
    {
        if (!await WaitForSlot(message)) return;
        Begin(message, resume: false);
        Save();
    }

    /// <summary>The model profile it started on ("Deep"), if one was picked.</summary>
    [ObservableProperty] public partial string Profile { get; set; } = "";
    /// <summary>Its profile has <c>Hooks: off</c> (WOR-0236): its sessions start without the person's Claude Code hooks.</summary>
    public bool NoHooks { get; private set; }
    /// <summary>Its profile has <c>MCP: none</c> (WOR-0467): its sessions start with no MCP servers in place of the project's ticked set.</summary>
    public bool NoMcp { get; private set; }
    bool _handPicked, _ended;
    // where its first session may come from ready started (WOR-0235); asked once, by the first Begin
    Func<string, AgentSession?>? _takeSpare;
    // the clock its first session takes over: started when the agent was made (WOR-0206); a resumed session starts its own
    AgentTimings? _firstClock;

    /// <summary>Wait for the profile (a rule's is there at once; Haiku's takes a few seconds), take its model
    /// and effort unless the person picked their own meanwhile, then send the first message. While Haiku picks,
    /// claude is already starting (WOR-0233) on the person's own settings: Claude Code starts up (node, SessionStart
    /// hooks, MCP servers) before any message comes, and takes set_model and apply_flag_settings before the first,
    /// so the start-up overlaps the pick and the picked model and effort are sent ahead of the held message. A rule's
    /// pick (known once profiles.md is read) starts it on the profile's own command line as before, so a spare session
    /// (WOR-0235) still fits and Hooks: off (WOR-0236) is on it from the start.</summary>
    async Task StartOnProfile(ProfilePicking picking, string prompt)
    {
        ProfilePick? pick = null;
        var clock = _firstClock; // Begin hands it to the session
        clock?.PickStarted();
        AgentSession? early = null;
        var earlyNoHooks = false;
        var earlyNoMcp = false;
        // a pending agent's model is picked while it waits (WOR-0245), and it starts no claude early: the cap is on processes
        if (_slot is not null) State = AgentState.Pending;
        else if (!picking.Result.IsCompleted)
        {
            _whilePicking = []; // what's sent meanwhile goes after the first message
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
                if (early is null) { _whilePicking = null; return; } // couldn't start claude: it says so, and the pick changes nothing
                Activity = "Picking a model…";
            }
        }
        try { pick = await picking.Result; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
        clock?.PickEnded(pick?.Profile.Name, pick?.Why);
        var held = _whilePicking ?? [];
        _whilePicking = null;
        if (_ended) return; // closed or forgotten while it was being picked (End ended any claude it had started)
        // hooks go by the profile whatever was picked by hand: the model and effort boxes don't say anything about them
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
            // the pick's hooks or MCP setting differs from what it started with, which only a new process can take (--settings, --mcp-config)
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
            // its claude ended while the model was picked (an exit that failed already said why)
            if (!Items.OfType<NoteItem>().Any(n => n.Bad))
                Items.Add(new NoteItem("Claude ended while its model was being picked, so nothing was sent. Start a new agent.", true));
            Activity = "Claude ended while its model was being picked.";
            State = AgentState.Exited;
        }
        Save();
    }

    /// <summary>What its next session needs read or made on disk first (WOR-0318: its artifact, mistake-log and reports
    /// folders, and its MCP flags worked out; WOR-0342: and the rest of Begin's disk work), done on the pool: for its first
    /// session as it was made, for a later one as Begin asks. Null once Begin has taken it.</summary>
    Task<Launch>? _prepared;

    /// <summary>What a session starts with that needs the disk (WOR-0342), worked out on the pool: <see cref="Begin"/> on the
    /// UI thread reads nothing. Before it, a saturated D: held the window 13 to 28 s (stalls.log 2026-12-06 08:54, 08:57)
    /// in McpServers' reads of ~/.claude.json and the plugins, and a Fettle chat's InstanceConfig.Load.</summary>
    /// <param name="Mcp">Its MCP flags (<see cref="McpArgs"/>).</param>
    /// <param name="Args">Its arguments made afresh (<see cref="FreshArgs"/>, or a Fettle chat's first); null: its own stand.</param>
    /// <param name="FolderHere">Whether its folder is on this machine.</param>
    /// <param name="Texts">For a session that may take a spare (WOR-0235): the text of each file its arguments name, which
    /// is part of the spare's key; null otherwise.</param>
    /// <param name="DefaultModel">What "default" runs on in its folder (<see cref="AgentChoices.DefaultModelKept"/>), for Optimise tokens.</param>
    internal sealed record Launch(IReadOnlyList<string> Mcp, List<string>? Args, bool FolderHere, IReadOnlyDictionary<string, string>? Texts, string? DefaultModel = null);

    static Task<Launch> PrepareLaunch(DesktopSeams services, string cwd, Task<IReadOnlyList<string>?>? ready, Func<IReadOnlyList<string>>? mcp,
        Func<IEnumerable<string>>? args, List<string> argsNow, bool spare, bool noHooks) =>
        Task.Run(async () =>
        {
            IReadOnlyList<string>? flags = null;
            if (ready is not null) try { flags = await ready.ConfigureAwait(false); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            if (flags is null && mcp is not null) try { flags = mcp(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            flags ??= McpServers.LaunchArgs(null, services.InstanceFolder, McpServers.Sources.Here(services.Environment));
            List<string>? made = null;
            if (args is not null) try { made = args().ToList(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            IReadOnlyList<string> hooks = noHooks || spare ? ModelProfiles.NoHooksArgs() : []; // its file checked here, so Begin only names it
            var texts = spare ? SpareSession.FileTexts([.. made ?? argsNow, .. flags, .. hooks]) : null;
            bool here;
            try { here = Directory.Exists(cwd); } catch (Exception) { here = false; }
            string? model = null;
            try { model = AgentChoices.DefaultModelKept(cwd, services.Environment); } catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
            return new Launch(flags, made, here, texts, model);
        });

    /// <summary>Wait, without holding the UI thread, for <see cref="_prepared"/>: it shows as starting meanwhile, so it counts
    /// as at work.</summary>
    async Task Prepared()
    {
        if (_prepared is not { IsCompleted: false } p) return;
        if (State != AgentState.Pending) { State = AgentState.Starting; Activity = "Starting…"; SetPhase("starting Claude"); }
        try { await p; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
    }

    /// <summary>Start its first session with the first message, then what was sent while its model was picked.</summary>
    void BeginWith(string prompt, List<string> held)
    {
        Begin(prompt, resume: false);
        SendAfter(held);
    }

    /// <summary>What was held for a session Begin just started; when Begin is still waiting on its <see cref="Launch"/>,
    /// they wait with it.</summary>
    void SendAfter(List<string> held)
    {
        if (_session is { } session) foreach (var m in held) Deliver(session, m);
        else _bringingIn?.AddRange(held);
    }

    /// <summary>The pick is in (WOR-0233): tell the session started early what to run on, then send the message held for it.
    /// A model or effort picked by hand meanwhile was told to the session at once (<see cref="Picked"/>), so it matches here.</summary>
    void SendHeld(AgentSession session, IReadOnlyList<string> messages)
    {
        var (model, effort) = Running();
        if (model != _runModel) session.SetModel(model ?? AgentChoices.Default);
        if (effort != _runEffort) session.SetEffort(effort ?? AgentChoices.Default);
        (_runModel, _runEffort) = (model, effort);
        NoteTokenSaver(model, effort);
        foreach (var m in messages) Deliver(session, m); // after the set_model and apply_flag_settings: stdin is written in order
        TurnBegins("Starting…");
        State = AgentState.Starting;
    }

    /// <summary>While its model is picked (its first message held): what the person sent meanwhile, sent after that first
    /// message. Null otherwise.</summary>
    List<string>? _whilePicking;

    /// <summary>Optimise tokens lowers what it starts on: the transcript says so.</summary>
    void NoteTokenSaver(string? runModel, string? runEffort)
    {
        if (runModel != _model || runEffort != _effort)
            Items.Add(new NoteItem($"Optimise tokens is on: starting on {TokenSaver.Describe(runModel, runEffort)} (it was given {TokenSaver.Describe(_model, _effort)})", false));
    }

    /// <summary>The MCP flags each session it starts or resumes gets (WOR-0208, <see cref="McpServers.LaunchArgs"/>), asked
    /// afresh every time so a server ticked on the Context page reaches it from its next start. Never saved with it. Not set:
    /// none at all (--strict-mcp-config alone).</summary>
    public Func<IReadOnlyList<string>>? McpArgs { get; set; }
    /// <summary>What starts this agent's claude (WOR-0492), set by whatever lists it; null: the real one.</summary>
    public IAgentLauncher? Launcher { get; set; }

    /// <summary>Set for Bench's chats: turns what the person typed into what's sent (adds where they are).</summary>
    public Func<string, string>? Wrap { get; set; }

    /// <summary>Send a message that shows as <paramref name="shown"/> but goes to Claude as <paramref name="sent"/>.</summary>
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
        if (_whilePicking is not null && !_ended) { _whilePicking.Add(sent); return; } // its model is being picked: goes after the first message
        if (_bringingIn is not null) { _bringingIn.Add(sent); return; } // its conversation is being copied in: goes after the resume
        if (_session is null) { Resume(sent); return; }
        Deliver(_session, sent);
        TurnBegins("Thinking…");
        State = AgentState.Working;
    }

    /// <summary>Like <see cref="Say"/> for a saved agent, but its resume waits for <see cref="Go"/> (WOR-0457: the project's cap
    /// holds a resume back as it does a new agent). True: it is now pending and the caller lists it in its line; false: it
    /// could not wait (not a plain saved agent, or another machine's) and was sent as <see cref="Say"/> would.
    /// Nothing about the wait is saved: its record stays that of a saved agent.</summary>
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

    string? _heldResume; // SayWhenFree: what Go resumes it with
    // ---- Resume that fails starts fresh from the transcript (AGE-0002, ResumeFallback in Core). Every resume goes through
    // Resume; until the resumed session's first turn ends well, a refusal (ResumeFallback.RefusedTurn / RefusedExit) writes
    // transcript.md beside its record and starts a fresh session in the same folder, opened as the plan settled.

    bool _resuming;          // this session was started with --resume and no turn of it has ended well yet
    bool _started;           // this session sent its init (a session started)
    int _history = -1;       // the index of the message being resumed with: what's before it is the transcript
    string? _resumeMessage;  // what the resumed session was sent, for the fresh one to carry

    /// <summary>Carry a saved agent (or one whose session ended) on with a message just shown in its transcript: resume its
    /// conversation, or with none to resume, start fresh from its transcript. A folder not on this machine starts nothing.</summary>
    void Resume(string sent)
    {
        _history = Items.Count - 1;
        if (SessionId is null) { if (!FolderMissing()) StartFresh(ResumeFallback.NoSession, sent); return; }
        Items.Add(new NoteItem("Resuming the session…", false));
        Begin(sent, resume: true);
    }

    /// <summary>Its folder isn't on this machine (a repo not cloned here, a worktree not added): it says so and nothing starts.</summary>
    bool FolderMissing()
    {
        if (Directory.Exists(Cwd)) return false;
        var says = ResumeFallback.MissingFolder(Cwd);
        Items.Add(new NoteItem(says, true));
        Activity = OneLine(says);
        MarkTurnEnded(); // AGE-0006: nothing runs here
        State = SessionId is not null ? AgentState.Saved : AgentState.Exited;
        Save();
        return true;
    }

    /// <summary>The conversation won't resume (<paramref name="why"/>): write the transcript up to the message being sent to
    /// <c>transcript.md</c> beside its record, then start a fresh session in the same folder whose first message names that
    /// file, quotes the last few exchanges and carries <paramref name="message"/>. Its new session id is saved when it starts.</summary>
    void StartFresh(string why, string message)
    {
        _resuming = false;
        var dead = _session;
        _session = null; // what the refused session still reports is dropped (Begin's inbox reads only the current one)
        Background = [];
        if (dead is not null) _ = dead.DisposeAsync().AsTask();
        var history = Items.Take(Math.Clamp(_history, 0, Items.Count)).Select(ToRecord).OfType<ItemRecord>().ToList();
        // what the person sent while the refused session was starting went to it: the fresh one carries that too
        var since = Items.Skip(Math.Clamp(_history + 1, 0, Items.Count)).OfType<UserItem>().Select(u => u.Text).ToList();
        if (since.Count > 0) message = string.Join("\n\n", [message, .. since]);
        var file = ResumeFallback.TranscriptFile(StoreFolder ?? Path.Combine(Path.GetTempPath(), "darg-transcripts"), Id);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, ResumeFallback.Transcript(Name, Id, Cwd, CardId, SessionId, history, DateTime.Now));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Items.Add(new NoteItem($"Couldn't resume: {why}; and couldn't write its transcript to start fresh: {e.Message}", true));
            Activity = OneLine($"Couldn't resume: {why}");
            MarkTurnEnded(); // AGE-0006: nothing runs here now
            State = SessionId is not null ? AgentState.Saved : AgentState.Exited;
            Save();
            return;
        }
        Items.Add(new NoteItem(ResumeFallback.Note(why, file), false));
        // the fresh session reads the transcript where it is: its folder goes in with --add-dir, kept for later resumes
        var folder = Path.GetDirectoryName(file)!;
        if (!_args.Where((a, i) => i > 0 && _args[i - 1] == "--add-dir").Any(a => string.Equals(Path.GetFullPath(a), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)))
            _args.AddRange(["--add-dir", folder]);
        SessionId = null; // the old one is dead: a failed start mustn't try it again
        Begin(ResumeFallback.Opening(file, why, history, message), resume: false);
        Save();
    }

    /// <summary>An agent from an earlier run of Darg: its transcript, and its session to resume.</summary>
    public AgentViewModel(DesktopSeams services, AgentRecord r, string storeFolder, IFileStore fileStore)
    {
        Services = services;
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
        // AGE-0006: the machine that last ran it; what it was waiting to do is only that machine's to do
        var staleMark = LoadMark(r);
        var mine = !OnOtherMachine;
        // it was waiting to start under its project's cap (WOR-0245): it waits again, in its place
        if (r.Pending is { } first && SessionId is null)
        {
            if (!mine) { _foreignPending = first; Activity = $"Waiting to start on {OtherMachine}."; return; }
            _slot = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = WaitAgain(first);
            return;
        }
        // it was waiting for the usage limit to reset when Darg closed: it still is (or carries on now)
        if (r.ContinueAt is { } at) { LimitHit = true; if (mine) WaitFor(at); else ContinueAt = at; }
        else CutOff = mine && WasCutOff();
        if (staleMark) Save(); // a turn marked running here when Darg last closed isn't running: the other machine may carry it on
    }

    // ---- Cut off mid-turn (WOR-0221): Darg closed, crashed or updated while a work or rework agent was at work on its card.
    // It comes back saved; the project resumes its session with CutOffMessage once its boards are read, if its card is
    // still being worked (AgentsViewModel.ResumeCutOff). Once at most: cut off again on that turn, it is left saved.

    /// <summary>Loaded cut off mid-turn and not yet seen to: a work or rework agent on a card, with a session to resume,
    /// whose transcript just stops (no "Turn done", no error, not closed on purpose by Close or Fettle).</summary>
    public bool CutOff { get; private set; }
    /// <summary>Cut off again on the turn Darg resumed it for: left saved and listed, for the person (a send carries it on).</summary>
    public bool LeftCutOff { get; private set; }
    /// <summary>Darg resumed it by itself and that turn hasn't ended (saved as <see cref="AgentRecord.AutoResumed"/>).</summary>
    public bool AutoResumed => _autoResumed;
    bool _autoResumed;

    bool WasCutOff() =>
        !OnOtherMachine && Purpose is AgentPurposes.Work or AgentPurposes.Rework && CardId is not null && SessionId is not null
        && CutMidTurn;

    /// <summary>Saved with its transcript stopping mid-turn: Darg closed, crashed or updated under it (no "Turn done", no
    /// error, not closed on purpose by Close or Fettle), whatever kind of agent it is.</summary>
    public bool CutMidTurn => State == AgentState.Saved && Items.Count > 0 && !FinishedTurn && !EndedInError
        && !(Items[^1] is NoteItem { Bad: false } n && n.Text.StartsWith("Session closed", StringComparison.Ordinal));

    /// <summary>Its last turn stopped on a usage limit: known while the session lasts (<see cref="LimitHit"/>), and read from
    /// the transcript after a restart (the limit's words last, as a reply or an error note), since only a wait set to carry
    /// on is saved.</summary>
    public bool StoppedOnLimit => LimitHit
        || State is AgentState.Saved or AgentState.Idle
        && Items.LastOrDefault(i => !(i is NoteItem { Bad: false } c && ClosedAfterTurn(c.Text))) switch
        {
            NoteItem { Bad: true } n => UsageLimit.IsLimit(n.Text),
            TextItem t => UsageLimit.IsLimit(t.Text),
            _ => false,
        };

    /// <summary>Its work on its card was cut short without failing (WOR-0284), as a queue reads it: not live, and stopped on
    /// a usage limit with nothing set to carry it on, cut off mid-turn by Darg closing (and not about to be resumed), cut
    /// off again on the turn Darg resumed it for, or a flow's stage whose flow ended with Darg.</summary>
    public bool CutShort => !IsLiveOnCard && !CutOff && !Gone
        && (StoppedOnLimit || LeftCutOff || CutMidTurn || Purpose == AgentPurposes.Flow && Flow is null);

    /// <summary>See to a cut-off agent once its card's place is known: resume its session (its card still being worked, and
    /// not resumed by Darg already on the turn that was cut off), leave it saved and listed (it was), or let it go as a
    /// finished task (its card moved on, or a newer agent has it). Returns whether it was resumed.</summary>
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
        Save(); // marked before its session starts: a crash right now still counts this as its one resume
        return true;
    }

    /// <summary>The line a cut-off agent gets when it was cut off again on the turn Darg resumed it for.</summary>
    public const string CutOffAgainNote = "Cut off mid-turn again on the turn Darg resumed it for: not resumed a second time. Send a message to carry on.";

    /// <summary>Start (or resume) the Claude session and send it a message.</summary>
    /// <summary>Its project is closing (removed in Setup, or a test's app ending): end the session and never start
    /// one again, whatever asks after this: a model pick coming in, a message, carrying on after a usage limit.
    /// Without it, work queued by a closed project started agents in the next test's sandbox (WOR-0131).</summary>
    public void Shut()
    {
        _shut = true;
        End();
        PhaseClock.Stop(this);
    }
    bool _shut;

    /// <param name="message">What to send it; null: start the process and send nothing yet (its model is still being
    /// picked, <see cref="StartOnProfile"/>), so it starts up meanwhile.</param>
    void Begin(string? message, bool resume)
    {
        if (_shut) { Items.Add(new NoteItem("Not started: its project has closed.", false)); return; }
        // its conversation (and card branch) copied in first (AGE-0005, AGE-0008): fetching the branch can make a missing worktree
        if (resume && !_broughtIn && SessionId is { } sid && StoreFolder is { } store && (CardBranchOf is not null || Directory.Exists(Cwd)))
        { BringIn(message, sid, store); return; }
        // what it starts with that needs the disk is worked out on the pool, never here (WOR-0342): wait for it if it isn't in
        if (_prepared is not { IsCompleted: true } prepared)
        {
            _prepared ??= PrepareLaunch(Services, Cwd, null, McpArgs, resume && SessionId is not null ? FreshArgs : null, [.. _args],
                spare: !resume && _takeSpare is not null, noHooks: NoHooks);
            AwaitLaunch(message, resume);
            return;
        }
        _prepared = null;
        var launch = prepared.IsCompletedSuccessfully ? prepared.Result : new Launch(McpServers.LaunchArgs(null, Services.InstanceFolder, McpServers.Sources.Here(Services.Environment)), null, true, null);
        _broughtIn = false;
        if (!launch.FolderHere && FolderMissing()) return; // AGE-0002: says which repo or worktree is missing, and starts nothing
        Resting = false;
        _resuming = resume && SessionId is not null;
        _resumeMessage = _resuming ? message : null;
        _started = false;
        LeftCutOff = false; // carried on: from here it is any other agent at work
        using var timing = StallWatch.Shared.Section("Agent.Begin");
        try
        {
            if (launch.Args is { } fresh) { _args.Clear(); _args.AddRange(fresh); }
            if (_defaultModel is null && launch.DefaultModel is { } named) NameDefaultModel(named); // read on the pool, before Running() needs it
            List<string> args = resume && SessionId is not null ? ["--resume", SessionId, .. _args] : [.. _args];
            var (runModel, runEffort) = Running();
            args.AddRange(AgentChoices.LaunchArgs(runModel, runEffort, _mode));
            args.AddRange(NoMcp ? ModelProfiles.NoMcpArgs : launch.Mcp);
            if (NoHooks) args.AddRange(ModelProfiles.NoHooksArgs());
            if (message is not null) NoteTokenSaver(runModel, runEffort); // held: said once the pick says what it runs on
            AgentSession session;
            var clock = _firstClock ?? new AgentTimings(Id);
            _firstClock = null;
            var take = resume ? null : _takeSpare;
            _takeSpare = null;
            // a spare started with exactly these args is already past start-up: its first reply skips it (WOR-0235)
            if (take is not null && take(SpareSession.KeyFor(Cwd, args, ArtifactHost.Server?.ApiUrl, launch.Texts)) is { } spare) { session = spare; session.Retime(clock); }
            else using (StallWatch.Shared.Section("AgentSession.Start")) session = AgentSession.Start(Cwd, extraArgs: args, apiUrl: ArtifactHost.Server?.ApiUrl, timings: clock, launcher: Launcher);
            _session = session;
            // a resumed process reports the totals its conversation's last clean exit wrote plus its own: its turns are told
            // from them (WOR-0249); read off the UI thread by BringIn, here only for an agent with no store folder
            if (resume && SessionId is { } resumed) session.CarryTokens(_resumeTokens ?? SessionCarry.CarriedTokens(SessionCarry.Projects(Services.Environment), Cwd, resumed));
            _resumeTokens = null;
            (_runModel, _runEffort) = (runModel, runEffort);
            // a session closed on request still reports its last events and its exit: they're not news. Streamed text comes
            // in batches, a post every few frames rather than per token (WOR-0234); each event keeps when it was read, on the
            // reading thread, so how long the transcript takes to show it goes to agents.log (WOR-0224)
            var inbox = new StreamInbox(a => Dispatcher.UIThread.Post(a), events =>
            {
                foreach (var (e, read) in events)
                {
                    if (_session != session) return;
                    On(e);
                    clock.Shown(e, System.Diagnostics.Stopwatch.GetElapsedTime(read));
                }
            });
            inbox.Pace = () => StreamInbox.PaceFor(Volatile.Read(ref _streamedLength)); // asked on the reading thread
            session.Event += inbox.Add;
            if (message is not null)
            {
                Deliver(session, message); // queued: it never waits for claude to read (WOR-0076)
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

    /// <summary>Begin once <see cref="_prepared"/> is in (WOR-0342): it shows as starting meanwhile, and what is sent waits
    /// with it, as while its conversation is brought in; ended meanwhile, it never starts.</summary>
    void AwaitLaunch(string? message, bool resume)
    {
        var held = _bringingIn = [];
        State = AgentState.Starting;
        if (message is not null) { Activity = "Starting…"; SetPhase("starting Claude"); }
        _prepared!.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (_bringingIn != held) return; // ended or forgotten meanwhile
            _bringingIn = null;
            Begin(message, resume);
            SendAfter(held);
        }), TaskScheduler.Default);
    }

    // ---- Its Claude conversation travels with it (AGE-0005, SessionCarry): kept in its .darg folder's session/ after
    // every turn, and copied back under this machine's key before a resume when Claude's folder here lacks it.

    /// <summary>While its conversation is being copied in before a resume: what was sent meanwhile, sent after the
    /// message that resumes it. Null otherwise; <see cref="End"/> clears it, so a resume ended meanwhile never starts.</summary>
    List<string>? _bringingIn;
    bool _broughtIn;

    /// <summary>Before <c>--resume</c>: copy its saved conversation in off the UI thread (after any copy of the turn
    /// before), then resume as asked.</summary>
    void BringIn(string? message, string sessionId, string store)
    {
        var held = _bringingIn = [];
        State = AgentState.Starting;
        var cwd = Cwd;
        var folder = AgentStore.AgentFolder(store, Id);
        var branchOf = CardBranchOf;
        var ending = _ending;
        SessionCarry.BringLater(SessionCarry.Projects(Services.Environment), cwd, sessionId, folder).ContinueWith(t =>
        {
            // the totals its process will carry on from, once the last one has written them as it exits (WOR-0249)
            try { ending.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
            var carried = SessionCarry.CarriedTokens(SessionCarry.Projects(Services.Environment), cwd, sessionId);
            // its card branch too, after any push of the turn before (AGE-0008): checked out where its history names it
            var branch = BranchLater(() => branchOf?.Invoke() is { } at ? [CardTravel.Bring(at)] : []).Result;
            Dispatcher.UIThread.Post(() =>
            {
                if (_bringingIn != held) return; // ended or forgotten meanwhile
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

    // ---- Its card branch travels with it (AGE-0008, CardTravel): pushed when a turn ends with commits no remote has, and
    // fetched and checked out at the same worktree path before a resume where it isn't.

    /// <summary>Set by the agents list for a card agent: its branch and repo, read off the UI thread; null result: no git repo.</summary>
    public Func<CardBranchAt?>? CardBranchOf { get; set; }
    Task _branchWork = Task.CompletedTask;
    readonly object _branchLock = new();
    /// <summary>The last line about its branch added at a turn's end, so the same one isn't said after every turn.</summary>
    string? _lastBranchNote;
    /// <summary>How its branch stood after the last turn's branch work (<see cref="CardTravel.Look"/>), touched only inside
    /// <see cref="BranchLater"/>, which runs one at a time; null: look in full next turn.</summary>
    string? _branchSeen;

    /// <summary>Branch work in the background, one at a time in order for this agent (a push before the next resume's fetch).
    /// A failure is a note, never a crash.</summary>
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

    /// <summary>A card agent's turn ended: push its branch if it has commits no remote has, and say what stays here.</summary>
    void CarryBranch()
    {
        if (CardBranchOf is not { } of || StoreFolder is null) return;
        BranchLater(() =>
            {
                if (of() is not { } at) return [];
                // WOR-0325: a turn that left the branch and its worktree as they were runs one git process, not five
                var lines = CardTravel.AfterTurn(at, _branchSeen, out var seen);
                _branchSeen = seen;
                return lines.Select(l => new CardTravel.Result(l.StartsWith("Pushed ", StringComparison.Ordinal), l)).ToList();
            })
            .ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (Gone) return;
                var said = false;
                foreach (var r in t.Result)
                {
                    if (r.Note == _lastBranchNote) continue;
                    // "stays here" lines are news, not failures; a push that failed is
                    Items.Add(new NoteItem(r.Note, r.Note.StartsWith("Couldn't", StringComparison.Ordinal)));
                    _lastBranchNote = r.Note;
                    said = true;
                }
                if (said) Save();
            }), TaskScheduler.Default);
    }

    /// <summary>A turn ended (or its session did): keep a copy of its conversation in its own folder, in the background.
    /// Only for a saved agent; one forgotten meanwhile gets none.</summary>
    void KeepConversation()
    {
        if (StoreFolder is not { } store || SessionId is not { } sid || Gone) return;
        SessionCarry.KeepLater(SessionCarry.Projects(Services.Environment), Cwd, sid, AgentStore.AgentFolder(store, Id), () => !Gone);
    }

    /// <summary>Forgotten: off the list and its file deleted. Nothing saves it again (the session's exit, which comes after
    /// <see cref="End"/>, wrote a forgotten agent's file back, WOR-0183).</summary>
    public bool Gone { get; set; }

    // ---- The list follows the disk (AGE-0007): what its owner needs to tell a record changed elsewhere from its own save.

    /// <summary>Live here: a session open, at work, waiting to start, set to carry on after a usage reset, or a flow stage.
    /// Its record changed or deleted on disk is left alone; its next save writes what it holds.</summary>
    public bool LiveHere => _session is not null || State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou or AgentState.Pending
        || ContinueAt is not null && !OnOtherMachine || Flow is not null; // another machine's wait is that machine's (AGE-0006)
    /// <summary>The <see cref="AgentRecord.Updated"/> it was loaded with or last saved: a record on disk with another was written elsewhere.</summary>
    public DateTime SavedUpdated { get; private set; }
    /// <summary>When it last asked to be saved: a read of its folder begun before then may not have its save yet.</summary>
    public DateTime SaveAskedAt { get; private set; }
    /// <summary>As its owner holds it, for <see cref="StoreFollow.Diff"/>.</summary>
    public ListedAgent Listed() => new(Id, LiveHere, SavedUpdated, SaveAskedAt);

    /// <summary>Loaded because its file appeared or changed while Darg ran (AGE-0007), not at start-up: a transcript that
    /// just stops was written by a turn running somewhere else, not cut off by this Darg closing, so it isn't resumed.</summary>
    public void ArrivedFromDisk() => CutOff = false;

    /// <summary>Write this agent to its store (after every turn and on exit).</summary>
    public void Save()
    {
        if (StoreFolder is null || Gone) return;
        using var timing = StallWatch.Shared.Section("Agent.Save");
        SaveAskedAt = DateTime.Now;
        try
        {
            if (StoreOf?.Invoke(this) is { } now && !string.Equals(Path.GetFullPath(now).TrimEnd('\\', '/'), Path.GetFullPath(StoreFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                var was = StoreFolder;
                StoreFolder = now;
                // moved: its pictures with it (AGE-0004), and one copy of it, in its new place
                var (from, to) = (AgentStore.AgentFolder(was, Id), AgentStore.AgentFolder(now, Id));
                AgentPictures.Move(from, to);
                foreach (var tool in Items.OfType<ToolItem>()) tool.Rebase(from, to);
                AgentStore.Delete(was, Id);
            }
            // the record is a snapshot taken here; it is written in the background (WOR-0076)
            SavedUpdated = SaveAskedAt;
            _machine ??= _here; // a record from before machines were marked was this machine's (AGE-0006)
            AgentStore.SaveLater(StoreFolder, Record(Items.Select(ToRecord).OfType<ItemRecord>().ToList()));
        }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); /* a failed save must never take the agent down */ }
    }

    /// <summary>Its record as saved, holding <paramref name="items"/> as its transcript.</summary>
    AgentRecord Record(List<ItemRecord> items) => new()
    {
        Id = Id, Name = Name, Cwd = Cwd, CardId = CardId, Purpose = Purpose, Project = Project, Plan = Plan, SessionId = SessionId, Args = [.. _args],
        Model = _model, Effort = _effort, Mode = _mode, ModelByHand = _modelByHand, EffortByHand = _effortByHand, ContinueAt = ContinueAt, AutoResumed = _autoResumed,
        NoHooks = NoHooks, NoMcp = NoMcp, Pending = PendingMessage ?? _foreignPending, Machine = _machine, TurnStarted = _turnStarted,
        Created = _created, Updated = SavedUpdated, Items = items,
    };

    /// <summary>Running here (WOR-0259, <see cref="RunningAgents"/>): at work, waiting on the person mid-turn, or waiting on a
    /// background task of its own. Not one waiting to start, which its record keeps (WOR-0245), nor another machine's.</summary>
    public bool RunningHere => !Gone && !RunningElsewhere && (State is AgentState.Starting or AgentState.Working or AgentState.NeedsYou || InBackground);

    /// <summary>What <see cref="RunningAgents"/> keeps of it: who it is, what it was asked, its session, and its record with
    /// only that first message, so it can be listed again after a crash even once its own file is gone.</summary>
    public RunningEntry AsRunning(string projectId, string projectName)
    {
        var first = Items.OfType<UserItem>().FirstOrDefault()?.Text;
        var record = Record(first is null ? [] : [new() { Kind = "user", Text = RunningAgents.Clip(first) }]);
        record.Pending = null;
        record.TurnStarted = null;
        return new()
        {
            Id = Id, Project = projectId, ProjectName = projectName, Name = Name, Card = CardId, Purpose = Purpose, Session = SessionId,
            Cwd = Cwd, Prompt = RunningAgents.Clip(first), Since = DateTimeOffset.Now, Record = record,
        };
    }

    static ItemRecord? ToRecord(TranscriptItem i) => i switch
    {
        UserItem u => new() { Kind = "user", Text = u.Text },
        TextItem { Partial: true } => null, // only whole messages are kept (WOR-0234)
        TextItem t => new() { Kind = "text", Text = t.Text },
        NoteItem n => new() { Kind = "note", Text = n.Text, Bad = n.Bad },
        ToolItem t => ToolRecord(t),
        QuestionItem q => new() { Kind = "note", Text = "Asked: " + string.Join(" / ", q.Questions.Select(g => g.Question + (g.Chosen is null ? "" : $" → {g.Chosen}"))) },
        PermissionItem p => new() { Kind = "note", Text = $"Wanted {p.Tool}: {p.Decision ?? "no answer"}" },
        // an open card decision isn't kept (the board shows it again on its next read); a closed one stays as a line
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

    /// <summary>Where this agent's pictures go (AGE-0004): its own folder in its store; null while it has no store (it isn't
    /// saved, so they needn't travel).</summary>
    // WOR-0279: asked for on every tool call and result, and each ask read the instance config's stamp and every repo folder
    // (stalls.log: 'Agent event ToolCall' 7 to 26 s on the UI thread with nothing named inside it, while many agents ran
    // builds). What it holds changes only when the store folder does or Setup's picture setting is ticked, so it is kept a
    // little while per store folder.
    (string Store, long At, PictureHome Home)? _pictureHome;
    public long PictureHomeKeptMs { get; set; } = 30_000;

    // WOR-0358: making one still read the project list (PathTokens.ForStore, AgentPictures.Full) on the UI thread once per 30 s,
    // 646 ms with the drive busy. Now it is only the folder's name; the rest is read on first use, which is KeepCopy's task.
    public PictureHome? PictureHome()
    {
        if (StoreFolder is not { } store) return null;
        var now = Environment.TickCount64;
        if (_pictureHome is { } kept && kept.Store == store && now - kept.At < PictureHomeKeptMs) return kept.Home;
        var home = new PictureHome(AgentStore.AgentFolder(store, Id), store);        _pictureHome = (store, now, home);
        return home;
    }

    /// <summary>How a step's picture opens (WOR-0496): through this agent's shell, whichever the root gave it, read when clicked.</summary>
    TranscriptItem WithShell(TranscriptItem item)
    {
        if (item is ToolItem t) t.ShellSource = () => Shell;
        return item;
    }

    /// <summary>Opens a file the way the desktop does; the agents list that owns this agent sets it (nothing opens until then).</summary>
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
        if (_phase.Length > 0) { var wasQuiet = IsQuiet; _lastOutput = Now; if (wasQuiet) RefreshPhase(); } // any output ends the quiet warning (WOR-0466)
        switch (e)
        {
            // WOR-0259: a task notification Claude Code took without a turn (a resumed session's leftover background task
            // reported stopped, before it reads the message it was resumed with): the turn under way goes on
            case TurnFinished { NoTurn: true }:
                break;
            case SessionStarted s:
                // what it is, for agents.log's summary (WOR-0224): a chat with Wrap set is one of Fettle's
                _session?.Timings?.Describe(Purpose ?? (Wrap is not null ? "fettle" : AgentPurposes.Chat));
                Model = s.Model;
                if (_model is null && _runModel is null && !_args.Contains("--model")) NameDefaultModel(s.Model); // on the default: this is what it is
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
                if (_mode is not null) _mode = m.Mode == AgentChoices.Default ? null : m.Mode; // left plan mode: resume where it is now
                break;
            case ModelChanged mc:
                Model = mc.Model;
                Items.Add(new NoteItem($"Model now {mc.Model}", false));
                break;
            case ControlFailed cf:
                Items.Add(new NoteItem($"Couldn't change that: {cf.Error}", true));
                break;
            case AssistantDelta d:
                // the reply as it's written (WOR-0234): grow the text of its message's block, or start one. Found by its
                // block, not as "the one being written": two streams mixed (turns overlapping) still grow a reply each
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
                // the whole message replaces the text streamed for it, so it shows once
                if (Streamed(i => Whole(i, t)) is { } partial)
                {
                    partial.Text = t.Text;
                    partial.Partial = false;
                }
                else Items.Add(new TextItem(t.Text) { Block = (t.MessageId ?? "", -1) });
                if (Working) { Activity = OneLine(t.Text); SetPhase("thinking"); }
                break;
            case ToolCall c:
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
                using (StallWatch.Shared.Section("ToolItem.SetResult")) tool.SetResult(r, Cwd, FileStore, PictureHome());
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
                SettleStreamed(); // a reply cut off mid-stream stays as it was shown
                _autoResumed = false; // the turn it was resumed for has ended: a later cut-off resumes again
                _resuming = false;
                OutOfUsage(f);
                KeepConversation();
                CarryBranch();
                break;
            // a resumed session refused before a session started, or its first turn failed over the conversation (AGE-0002)
            case TurnFinished f when _resuming && ResumeFallback.RefusedTurn(_started, f.IsError, f.Text) is { } refused:
                SettleStreamed();
                StartFresh(refused, _resumeMessage ?? ResumeFallback.CarryOn);
                break;
            case TurnFinished f:
                SettleStreamed(); // a reply cut off mid-stream (an interrupt) stays as it was shown
                _autoResumed = false;
                _resuming = false; // resumed: from here an error is the turn's own
                if (f.IsError) Items.Add(new NoteItem(f.Text, true));
                // Claude Code reports a cost on every turn, priced as if on the API; on a subscription
                // nothing is charged per turn, so only an API-key session shows it
                // how long it took, from agents.log's clock (WOR-0206): the first turn's counts from the agent being made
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
                // every turn's end is listed; only a failed one (or a question or ask) also pings the system (WOR-0469)
                Notify?.Invoke(f.IsError ? NotificationEntry.Failed : NotificationEntry.Finished,
                    Items.OfType<TextItem>().LastOrDefault()?.Text ?? f.Text);
                break;
            // a resumed session's process ended before a session started, with no result line to say why (AGE-0002)
            case SessionExited x when _resuming && ResumeFallback.RefusedExit(_started, x.ExitCode, x.Stderr) is { } refused:
                StartFresh(refused, _resumeMessage ?? ResumeFallback.CarryOn);
                break;
            case SessionExited x:
                _resuming = false;
                // a session we closed ourselves (resume later) isn't news; one that died is
                // WOR-0416: one Windows couldn't start even when tried again says so; its conversation is untouched
                var ended = StartFailure.Is(x.ExitCode, null, x.Stderr)
                    ? $"Session ended: Claude couldn't start ({SyncRound.ExitText(x.ExitCode)}). Send a message to try again."
                    : $"Session ended ({x.ExitCode}) {Last(x.Stderr)}";
                if (x.ExitCode != 0) Items.Add(new NoteItem(ended, true));
                _session = null;
                Background = []; // its tasks ended with it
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

    /// <summary>How long the reply streaming now is, so a long one is drawn in fewer, bigger batches (<see cref="StreamInbox.PaceFor"/>).</summary>
    int _streamedLength;

    /// <summary>Whether a whole message is the one a reply was streaming: the same message, and still being written or
    /// what streamed starts it (a message with two text blocks has a whole line for each, and a reply settled when an
    /// overlapping turn ended still gets its whole); a stream that names no message, a partial reply it starts with.</summary>
    static bool Whole(TextItem streamed, AssistantText t)
    {
        var starts = t.Text.StartsWith(streamed.Text.Trim(), StringComparison.Ordinal);
        return t.MessageId is { Length: > 0 } id && streamed.Block.MessageId is { Length: > 0 } was
            ? id == was && (streamed.Partial || starts)
            : streamed.Partial && starts;
    }

    /// <summary>The newest streamed reply among the transcript's last few items that matches (WOR-0234), without scanning a
    /// long transcript; null when none does.</summary>
    TextItem? Streamed(Func<TextItem, bool> match)
    {
        for (var i = Items.Count - 1; i >= 0 && i >= Items.Count - 20; i--)
            if (Items[i] is TextItem { Block.MessageId: not null } t && match(t)) return t;
        return null;
    }

    /// <summary>The turn ended: a reply still being written (cut off by an interrupt, its whole never sent) is as whole as
    /// it will get, so it settles as it stands: kept, saved and no longer read again by the phone.</summary>
    void SettleStreamed()
    {
        for (var i = Items.Count - 1; i >= 0 && i >= Items.Count - 20; i--)
            if (Items[i] is TextItem { Partial: true } t) t.Partial = false;
    }

    /// <summary>Whether a turn stopped because the usage limit was hit (the error text says so, or it failed after
    /// Claude Code said the limit was hit).</summary>
    bool IsLimit(TurnFinished f) =>
        UsageLimit.StoppedByLimit(f.IsError, f.Text, _rejected is not null, Items.OfType<TextItem>().LastOrDefault()?.Text);

    void OutOfUsage(TurnFinished f)
    {
        var text = f.Text.Length > 0 ? f.Text : Items.OfType<TextItem>().LastOrDefault()?.Text ?? "";
        var now = DateTimeOffset.Now;
        LimitResets = _rejected?.ResetsAt is { } r && r > now.AddDays(-1) ? r : UsageLimit.ResetFrom(text, now);
        // Claude Code says it as a reply too: shown once is enough
        if (Items.LastOrDefault() is not TextItem said || said.Text != text.Trim()) Items.Add(new NoteItem(text.Length > 0 ? text : "Out of usage", true));
        TurnFailed = true;
        LimitHit = true;
        MarkTurnEnded();
        State = AgentState.Idle;
        // a flow runs on its own, and a turn sent at the reset that hits a limit again (a weekly one, say)
        // was already asked to carry on: both wait again without asking
        // and so does any agent of a project with auto-continue on (WOR-0271)
        var again = UsageLimit.CarriesOnByItself(_continuing, InFlow, AutoContinue?.Invoke() == true);
        if (again) WaitFor(UsageLimit.ContinueAt(LimitResets, text, now));
        Activity = LimitLine;
        Save();
        if (!again) TurnEnded?.Invoke(true); // a flow that waits on this agent keeps waiting while it does
        // no notification: it waits for the reset on its own, nothing to decide (WOR-0078)
    }

    /// <summary>The first non-empty line of some text, without markdown heading marks, cut to fit a list row.</summary>
    internal static string OneLine(string? s, int max = 90)
    {
        var line = (s ?? "").Split(NewLines, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        line = line.TrimStart('#', '*', ' ');
        return line.Length > max ? line[..max].TrimEnd() + "…" : line;
    }
    static readonly char[] NewLines = [(char)13, (char)10];
    /// <summary>What the agent said in its last turn: its text since the last message it was sent.</summary>
    public string LastReply()
    {
        var since = Items.Count;
        while (since > 0 && Items[since - 1] is not UserItem) since--;
        return string.Join("\n\n", Items.Skip(since).OfType<TextItem>().Select(t => t.Text));
    }

    /// <summary>A line in the transcript from Darg itself (a flow saying where it is).</summary>
    public void AddNote(string text, bool bad = false)
    {
        Items.Add(new NoteItem(text, bad));
        Save();
    }

    static string Last(string s) => string.Join(" ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(3));

    /// <summary>Writes a message to the session with the pictures it names (WOR-0400, <see cref="MessageImages"/>), so
    /// one held, resumed or carried on still brings its pictures.</summary>
    void Deliver(AgentSession session, string text) => session.Send(text, MessageImages.In(text, FileStore));

    /// <summary>Pictures pasted, picked or dropped into the send box (WOR-0400), sent with the next message.</summary>
    public ObservableCollection<AttachedImage> Attachments => SendPictures.Items;
    public bool HasAttachments => Attachments.Count > 0;

    /// <summary>The send box's pictures; a pasted one is written into the agent's own previews/ folder, so it goes with it.</summary>
    PictureAttachments SendPictures => _sendPictures ??= MakePictures();
    PictureAttachments? _sendPictures;

    PictureAttachments MakePictures()
    {
        var p = new PictureAttachments(() => MessageImages.PastedPath(StoreFolder, Id, Path.Combine(InstanceConfig.Folder(env: Services.Environment), "shots"), DateTime.Now, FileStore),
            why => Items.Add(new NoteItem(why, true)));
        p.Changed += () => OnPropertyChanged(nameof(HasAttachments));
        return p;
    }

    /// <summary>A picture file picked or dropped: attached as it is, or as a PNG copy in the agent's folder when Claude
    /// wouldn't take it as it is (another kind, or too big to send). False, and a note, when it isn't a picture.</summary>
    public bool Attach(string path) => SendPictures.Attach(path);

    /// <summary>A picture from the clipboard (or a drop that carried no file): written as a PNG into the agent's own
    /// previews/ folder, scaled down to what Claude reads whole, and attached.</summary>
    public bool AttachBitmap(Bitmap image) => SendPictures.AttachBitmap(image);

    /// <summary>The pictures waiting in another copy's box (a chat swapped for the one read from disk), kept in this one.</summary>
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
        if (RunningOn is { } busy) { Activity = busy; return; } // the box is greyed; what's typed stays (AGE-0006)
        var text = MessageImages.With(typed.Length == 0 ? "What do you make of this picture?" : typed, SendPictures.Take());
        Compose = "";
        if (Wrap is not null) { Say(text, Wrap(text)); return; } // a Bench chat: it hears where Philip is
        _autoResumed = false; // the person's own turn: cut off, it is resumed again (WOR-0221)
        ClaimToSend(); // another machine's, free now: carried on here, and its transcript says so
        Items.Add(new UserItem(text, FileStore));
        if (_whilePicking is not null && !_ended) { _whilePicking.Add(text); return; } // its model is being picked: goes after the first message
        if (_bringingIn is not null) { _bringingIn.Add(text); return; } // its conversation is being copied in: goes after the resume
        if (_session is null) { Resume(text); return; } // a saved agent (or one whose session ended): carry on
        Deliver(_session, text);
        TurnBegins("Thinking…");
        State = AgentState.Working;
    }

    /// <summary>✎ Draw: the agent puts a canvas up through its own claude-draw tools, so the drawing comes back
    /// to this conversation. Whatever is in the compose box says what it's about.</summary>
    [RelayCommand]
    void Draw()
    {
        var about = Compose.Trim();
        Compose = "";
        var sent = ClaudeDraw.AskToDraw(about);
        Say(about.Length == 0 ? "✎ I want to draw something for you" : $"✎ I want to draw something for you: {about}", Wrap is null ? sent : Wrap(sent));
    }

    /// <summary>The project's mistake log (set by its owner); null hides ✗ Mistake.</summary>
    public string? MistakeLogFile { get; set; }
    /// <summary>The filesystem this agent reads pictures, mistake logs and message images through (WOR-0533); the app's composition hands it in.</summary>
    public IFileStore FileStore { get; }
    public string? ProjectName { get; set; }

    /// <summary>✗ Mistake: the agent logs its last reply as a mistake in the project's log. Whatever is in the
    /// compose box says what was wrong; with nothing typed it works that out, or asks.</summary>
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

    /// <summary>WOR-0503: the few sentences "Catch me up" wrote, shown above the transcript; never added to <see cref="Items"/>.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCatchUp))] public partial string? CatchUpText { get; set; }
    public bool HasCatchUp => !string.IsNullOrEmpty(CatchUpText);
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CatchUpCommand))] public partial bool CatchingUp { get; set; }

    /// <summary>Catch me up: a short plain-language summary of its recent turns, commits and open questions. Reads a copy
    /// of the transcript's words, asks Haiku off the UI thread (a deterministic line when it can't), and leaves the
    /// transcript and the saved record as they were.</summary>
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

    /// <summary>Close: end the Claude process but keep the agent, so sending it a message resumes the conversation.</summary>
    [RelayCommand]
    void Close() => CloseSession();

    /// <summary>Close (from the button, Close idle or Fettle). False: no session was open.</summary>
    public bool CloseSession(string? by = null)
    {
        if (_session is null) return false;
        var mid = Working || NeedsYou;
        End(stopWaiting: false); // closed while waiting for the reset, it resumes its session then
        var who = by is null ? "Session closed" : $"Session closed by {by}";
        Items.Add(new NoteItem(SessionId is null ? $"{who} before it began; start a new agent to carry on."
            : mid ? $"{who} mid-turn{ClosedTail}" : who + ClosedTail, false)); // FinishedTurn reads past the second
        Save();
        return true;
    }

    /// <summary>End the session (closed on request, forgotten, or its project is closing). What it was
    /// doing stops; the conversation can be resumed later if it has a session id.</summary>
    /// <param name="stopWaiting">False: keep waiting to carry on after a usage limit (only Close keeps it: the
    /// agent is still listed, and sending it a message resumes the session).</param>
    public void End(bool stopWaiting = true)
    {
        _ended = true;
        if (stopWaiting) _waitTimer?.Stop(); // ContinueAt stays saved: shown again, it waits again
        _slot?.TrySetResult(); // a pending one never starts now (let go, it sees it has ended)
        if (_heldResume is not null) { _heldResume = null; _slot = null; if (State == AgentState.Pending) State = AgentState.Saved; }
        if (_bringingIn is not null) { _bringingIn = null; _prepared = null; State = SessionId is not null ? AgentState.Saved : AgentState.Exited; } // its resume never starts
        MarkTurnEnded();
        var s = _session;
        if (s is null) return;
        _session = null;
        Background = []; // its background tasks end with its process
        // a question or permission still waiting can't be answered now: its buttons go quiet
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

    // WOR-0169: the decision this agent's card waits on, shown in its transcript too and linked to the card's, so
    // answering either closes both. Not an IPending: the agent isn't waiting on it (its turn has ended), so it
    // neither holds the card nor sets "needs you"; it isn't saved either, the board puts it back on the next read.

    /// <summary>The card decisions shown here that haven't been answered or closed.</summary>
    public IEnumerable<CardDecisionItem> OpenDecisions => Items.OfType<CardDecisionItem>().Where(i => i.Open);

    /// <summary>Show the card's open decision here, answered through <paramref name="decide"/> (the board's Decide:
    /// card id, answer, notes; returns what went wrong or null). One already shown for the card stays if it is the
    /// same decision, and is swapped for this one if the card's was rewritten.</summary>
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

    /// <summary>Whether it waits on the person for an answer to a question of its own (AskUserQuestion) it can still take.</summary>
    public bool AsksQuestion => Open && Items.OfType<QuestionItem>().Any(q => q.Pending);

    /// <summary>WOR-0243: what it waits on the person for and can still take, oldest first: its questions (AskUserQuestion)
    /// and permission asks, the transcript's own items, so its card's panel shows them with the same buttons and a pick
    /// there answers the agent as one in its chat does.</summary>
    public IReadOnlyList<TranscriptItem> PendingAsks => !Open ? [] :
        Items.Where(i => i is QuestionItem { Pending: true } or PermissionItem { Pending: true }).ToList();

    /// <summary>Its card's decision was answered on the card while it was asking in its chat too, as a rule the same
    /// question (WOR-0225): each question still waiting is settled with <paramref name="message"/> rather than left
    /// open on Needs you, where answering it again would only start it on the work Darg has already done.</summary>
    public void SettleQuestions(string shown, string message)
    {
        foreach (var q in Items.OfType<QuestionItem>().Where(q => q.Pending).ToList()) q.Settle(shown, message);
    }

    /// <summary>The card's decision was answered or closed elsewhere: its item here closes, saying how.</summary>
    public void CloseDecision(string cardId, string how)
    {
        foreach (var item in OpenDecisions.Where(i => i.CardId == cardId).ToList()) item.Close(how);
    }
}

/// <summary>A card's decision shown in its agent's transcript (WOR-0169): the same question and options as the card
/// panel's, and picking one here answers the card, as the panel, the API's decide and the phone do. It closes when
/// the card's decision is answered anywhere, or leaves the attention column.</summary>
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
    /// <summary>Recommended first, as the card panel has them; each says what picking it does.</summary>
    public IReadOnlyList<QuestionOption> Options { get; }
    /// <summary>How it was closed ("Answered: Works"); null while it is open.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Open))] public partial string? Outcome { get; set; }
    public bool Open => Outcome is null;
    /// <summary>What went wrong with the last pick, or a stay's note; "" when nothing.</summary>
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendOwnCommand))] public partial string OwnAnswer { get; set; } = "";

    public CardDecisionItem(string cardId, CardDecision decision, Func<string, string, string, string?> decide, AgentViewModel agent)
    {
        CardId = cardId; Decision = decision; _decide = decide; _agent = agent;
        Options = decision.Options.OrderByDescending(o => o.Recommended)
            .Select(o => new QuestionOption(o.Recommended ? o.Label + " (recommended)" : o.Label,
                (o.Description.Length > 0 ? o.Description + " " : "") + o.ActionText, false, () => Pick(o.Label))).ToList();
    }

    /// <summary>Answer the card's decision with this label (or words of the person's own).</summary>
    public void Pick(string answer)
    {
        if (!Open) return;
        var option = Decision.OptionFor(answer);
        if (_decide(CardId, answer, "") is { } error) { Note = error; return; }
        // a stay leaves the decision open on the card, so it stays open here too
        if (option?.Action == DecisionAction.Stay) { Note = $"{option.Label}: it stays in the attention column for now."; return; }
        Outcome = $"You picked: {option?.Label ?? answer.Trim()}";
        Note = "";
        _agent.Activity = $"{CardId}: you picked {option?.Label ?? answer.Trim()}";
    }

    /// <summary>Closed from outside (answered on the card, moved out of attention, shown on a newer agent): the
    /// agent's row stops saying the card waits on a decision, if that is still what it says.</summary>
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
    /// <summary>What was typed, without the lines naming the pictures sent with it (WOR-0400).</summary>
    public string Words => MessageImages.Words(Text);
    public bool HasWords => Words.Length > 0;
    /// <summary>The pictures sent with it that are here, as thumbnails; read once, when first drawn.</summary>
    public IReadOnlyList<Bitmap> Pictures => _pictures ??= MessageImages.In(Text, files).Select(AttachedImage.Thumb).OfType<Bitmap>().ToList();
    IReadOnlyList<Bitmap>? _pictures;
}

/// <summary>A picture waiting in the send box (WOR-0400): its file and a thumbnail.</summary>
public sealed record AttachedImage(string Path, Bitmap? Thumbnail)
{
    /// <summary>Past these a picture is sent as a scaled PNG copy: Claude takes 5 MB of base64 at most, and reads 1568
    /// pixels on the long side.</summary>
    public const long MaxBytes = 3_500_000;
    public const int MaxSide = 1568;

    public string Name => System.IO.Path.GetFileName(Path);

    public static Bitmap? Thumb(string path)
    {
        try { using var s = File.OpenRead(path); return Bitmap.DecodeToHeight(s, 120); }
        catch (Exception) { return null; }
    }
}
/// <summary>A reply of the agent's. While it is being written (WOR-0234) it is <see cref="Partial"/>: its text grows as
/// it streams, and the whole message replaces it when that lands; a partial one is never saved.</summary>
public sealed partial class TextItem(string text) : TranscriptItem
{
    [ObservableProperty] string _text = text;
    /// <summary>Still being written: what has streamed so far, not the whole message.</summary>
    public bool Partial { get; set; }
    /// <summary>The stream's message and content block this is the text of, while it is partial.</summary>
    internal (string? MessageId, int Index) Block { get; set; }
}
public sealed class NoteItem(string text, bool bad) : TranscriptItem
{
    public string Text { get; } = text;
    public bool Bad { get; } = bad;
}

/// <summary>A tool call: a one-line summary, and where it helps, what it touched shown directly:
/// the image read or written, an edit's diff, a written file's start.</summary>
public sealed partial class ToolItem : TranscriptItem
{
    /// <summary>The shell this step's pictures open through, read at the click (set by the agent that owns the step).</summary>
    internal Func<IShellOpen> ShellSource { get; set; } = () => NoShellOpen.Instance;
    public required string Name { get; init; }
    public required string Summary { get; init; }
    public Bitmap? Image { get; init; }
    public string? ImagePath { get; init; }
    public string? Removed { get; init; }
    public string? Added { get; init; }
    public string? Preview { get; init; }
    public bool HasImage => Image is not null;
    /// <summary>The machine the step ran on: the one holding the originals of the copies it keeps (AGE-0004).</summary>
    public MachineMark? Machine { get; init; }
    /// <summary>A copy of <see cref="ImagePath"/> kept with the agent, once made (set off the UI thread).</summary>
    public string? ImageCopy { get => Volatile.Read(ref _imageCopy); private set => Volatile.Write(ref _imageCopy, value); }
    string? _imageCopy;
    /// <summary>Said under the pictures when any of them is shown from its copy: where the original is.</summary>
    public string? CopyNote { get; private set; }
    public bool HasCopyNote => CopyNote is not null;
    public bool HasDiff => Removed is not null || Added is not null;
    public bool HasPreview => Preview is not null;
    /// <summary>The artifact this step wrote or changed, if it did: a button opens it in Artifacts.</summary>
    public string? ArtifactPath { get; init; }
    public bool HasArtifact => ArtifactPath is not null;
    [RelayCommand] void OpenArtifact() { if (ArtifactPath is not null) ArtifactHost.Open(ArtifactPath); }
    [ObservableProperty] public partial string? Result { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Ok))] public partial bool IsError { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Ok))] public partial bool Done { get; set; }
    /// <summary>Finished without an error: a tick. An error shows a cross instead.</summary>
    public bool Ok => Done && !IsError;
    /// <summary>Opened to show its detail where steps are shown folded (Fettle's box, WOR-0089); the Agents view always shows it.</summary>
    [ObservableProperty] public partial bool Expanded { get; set; }
    [RelayCommand] void ToggleExpanded() => Expanded = !Expanded;

    /// <summary>Images the step made or pointed at (a generator's output, a script's saved file, an image
    /// the tool sent back): thumbnails under the step; click one for the full image.</summary>
    public ObservableCollection<PreviewImage> Gallery { get; } = [];
    [ObservableProperty] public partial bool HasGallery { get; set; }
    /// <summary>Every picture the step points at, shown or not (one that isn't on this machine and has no copy is kept, so
    /// saving here never drops it for the machine that has it), in order: what is saved.</summary>
    readonly List<StepPicture> _pictures = [];
    /// <summary>The call's input as text, kept to look for image paths when its result comes.</summary>
    public string InputText { get; init; } = "";
    /// <summary>A Read of a picture file the step shows: the image its result carries is that file, not a new picture to keep.</summary>
    public bool ReadsPicture { get; init; }

    public void SetResult(ToolResult r, string cwd, IFileStore files, PictureHome? home = null)
    {
        Done = true;
        IsError = r.IsError;
        // Successful results are noise in the transcript; errors and short outputs are worth a line.
        if (r.IsError || Name is "Bash" or "PowerShell" or "Grep" or "Glob")
            Result = r.Text.Length > 1200 ? r.Text[..1200] + "\n…" : r.Text;
        if (r.IsError) return;
        // images the tool sent back: kept as files in the agent's own folder, so they come back (and travel) with it (AGE-0004).
        // Not a Read's: the real CLI sends the picture it read back as bytes, and that picture is the file the step points
        // at (shown from it, its path a token, a thumbnail kept only when another machine won't have it); writing the bytes
        // too kept every picture an agent looked at whole in .darg, tracked ones included, and showed it twice.
        foreach (var bytes in ReadsPicture ? [] : r.Images ?? [])
        {
            try
            {
                var dir = home is null ? Path.Combine(Path.GetTempPath(), "darg-previews") : AgentPictures.Folder(home.AgentFolder);
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, AgentPictures.NewName());
                File.WriteAllBytes(file, bytes);
                AddPreview(file);
            }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        }
        // images the result or the call names (not ones only searched for: a Glob's list of matches isn't a picture to show)
        if (Name is "Glob" or "Grep") return;
        foreach (var p in ImagePaths.Find(r.Text + "\n" + InputText, cwd, files))
            if (!string.Equals(p, ImagePath, StringComparison.OrdinalIgnoreCase) && AddPreview(p) is { } shown && home is not null)
                KeepCopy(home, p, shown.Thumb, copy => shown.Picture.Copy = copy);
    }

    /// <summary>Show a picture under the step; null if there are 12 already, it's there already or it won't load.</summary>
    public PreviewImage? AddPreview(string path) => Show(new StepPicture(path, null), path, null);

    PreviewImage? Show(StepPicture picture, string file, string? note)
    {
        if (_pictures.Any(g => string.Equals(g.Original, picture.Original, StringComparison.OrdinalIgnoreCase))) return null;
        if (Gallery.Count >= 12) return null;
        try
        {
            using var f = File.OpenRead(file);
            var shown = new PreviewImage(picture, file, Bitmap.DecodeToHeight(f, 260), () => ShellSource(), note);
            _pictures.Add(picture);
            Gallery.Add(shown);
            HasGallery = true;
            return shown;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Keep a copy of a picture another machine won't have (<see cref="AgentPictures.NeedsCopy"/>) in the agent's
    /// folder, the size the transcript shows it (<paramref name="shown"/>), or whole when the project says so. Decided and
    /// written off the UI thread (git, a PNG encode); <paramref name="done"/> gets the copy's path.</summary>
    static void KeepCopy(PictureHome home, string original, Bitmap shown, Action<string> done)
    {
        var dir = AgentPictures.Folder(home.AgentFolder);
        var size = $"{shown.PixelSize.Width}x{shown.PixelSize.Height}";
        var task = Task.Run(() =>
        {
            try
            {
                // home.Full and home.Tokens read the project list from disk (WOR-0358): only ever here, off the UI thread
                var copy = Path.Combine(dir, AgentPictures.CopyName(original, home.Full, size));
                if (!AgentPictures.NeedsCopy(original, home.AgentFolder, home.Tokens)) return;
                if (!File.Exists(copy))
                {
                    Directory.CreateDirectory(dir);
                    var tmp = copy + ".tmp";
                    if (home.Full) File.Copy(original, tmp, overwrite: true);
                    else using (var f = File.Create(tmp)) shown.Save(f);
                    File.Move(tmp, copy, overwrite: true);
                }
                done(copy);
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); /* no copy: it shows where the original is, as before */ }
        });
        lock (Copying) { Copying.RemoveAll(t => t.IsCompleted); Copying.Add(task); }
    }

    static readonly List<Task> Copying = [];

    /// <summary>For tests: every copy started so far written (or given up).</summary>
    public static void WaitForCopies(TimeSpan timeout)
    {
        Task[] all;
        lock (Copying) all = [.. Copying];
        Task.WaitAll(all, timeout);
    }

    /// <summary>The pictures as saved: the originals in order, and their copies (null where none, and no list when none has one).</summary>
    public (List<string>? Images, List<string?>? Copies) SavedPictures()
    {
        if (_pictures.Count == 0) return (null, null);
        var copies = _pictures.Select(p => p.Copy).ToList();
        return (_pictures.Select(p => p.Original).ToList(), copies.Any(c => c is not null) ? copies : null);
    }

    /// <summary>The agent's folder moved to another store (a chat joining a project): its pictures' paths follow.</summary>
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
            image = TryLoad(path!);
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
            ReadsPicture = c.Name == "Read" && image is not null }; // one that won't load here still shows from the bytes
        if (image is not null && home is not null) KeepCopy(home, path!, image, copy => item.ImageCopy = copy);
        return item;
    }

    /// <summary>A tool line from a saved transcript: each picture read again from disk if it's still there, else from the
    /// copy kept with the agent (AGE-0004), saying where the original is.</summary>
    public static ToolItem Restore(DesktopSeams services, ItemRecord r)
    {
        var fromCopies = new List<string>();
        Bitmap? image = null;
        if (AgentViewModel.IsImage(r.ImagePath))
        {
            if (File.Exists(r.ImagePath)) image = TryLoad(r.ImagePath!);
            else if (r.ImageCopy is { } c && File.Exists(c) && TryLoad(c) is { } fromCopy) { image = fromCopy; fromCopies.Add(r.ImagePath!); }
        }
        var item = new ToolItem
        {
            Name = r.Name ?? "", Summary = r.Summary ?? "", Image = image, ImagePath = r.ImagePath, Machine = r.Machine,
            Removed = r.Removed, Added = r.Added, Preview = r.Preview, Result = r.Result, IsError = r.Bad, Done = true,
            ArtifactPath = ArtifactIn(r.Name, r.Summary, services.InstanceFolder, services.Files), // a file step's summary is its path
        };
        item.ImageCopy = r.ImageCopy;
        var images = r.Images ?? [];
        for (var i = 0; i < images.Count; i++)
        {
            var picture = new StepPicture(images[i], r.ImageCopies is { } cs && i < cs.Count ? cs[i] : null);
            if (File.Exists(picture.Original)) { if (item.Show(picture, picture.Original, null) is null) item.Keep(picture); }
            else if (picture.Copy is { } copy && File.Exists(copy) && item.Show(picture, copy, item.WhereOriginal([picture.Original], services.Machine)) is not null)
                fromCopies.Add(picture.Original);
            else item.Keep(picture); // on no machine here: kept for the one that has it
        }
        item.CopyNote = fromCopies.Count == 0 ? null : item.WhereOriginal(fromCopies, services.Machine);
        return item;
    }

    void Keep(StepPicture picture)
    {
        if (!_pictures.Any(g => string.Equals(g.Original, picture.Original, StringComparison.OrdinalIgnoreCase))) _pictures.Add(picture);
    }

    /// <summary>Where the originals of pictures shown from copies are: on the machine the step ran on, or gone from this one.</summary>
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

    static Bitmap? TryLoad(string path)
    {
        try { using var f = File.OpenRead(path); return Bitmap.DecodeToWidth(f, 520); }
        catch (Exception) { return null; }
    }
}

/// <summary>Claude wants to run a tool that needs the person's say.</summary>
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

/// <summary>An AskUserQuestion, shown as its questions with an option button each.</summary>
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
            // WOR-0184: a picture the question, its options or their descriptions point at shows above it
            var about = text + "\n" + string.Join("\n", (q?["options"] as JsonArray ?? []).Select(o => (string?)o?["label"] + "\n" + (string?)o?["description"]));
            foreach (var path in ImagePaths.Find(about, cwd, _agent.FileStore, 4))
                try { using var f = File.OpenRead(path); group.Pictures.Add(new DecisionPicture(Bitmap.DecodeToWidth(f, 720), path)); }
                catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"AgentsViewModel: {swallowed.Message}"); }
            Questions.Add(group);
        }
    }

    /// <summary>Answered somewhere else (WOR-0225: the same question as its card's decision, answered on the card): the
    /// ask is declined with <paramref name="message"/>, which tells the agent what was decided and what Darg did, and
    /// each question shows <paramref name="shown"/>.</summary>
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

/// <summary>One question: its option buttons, and a box to type an answer of your own instead (the terminal's "Other").
/// A multiSelect question takes several options: they toggle, and Send picks sends them together, labels joined by commas.</summary>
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

/// <summary>A picture a step points at: the original's path, and the copy kept with the agent if one was needed (AGE-0004).</summary>
public sealed class StepPicture(string original, string? copy)
{
    public string Original { get; set; } = original;
    public string? Copy { get => Volatile.Read(ref _copy); set => Volatile.Write(ref _copy, value); }
    string? _copy = copy;
}

/// <summary>Where a step's pictures go and how (AGE-0004): its agent's folder in its store, the roots its paths are told
/// apart by, and whether its project keeps whole copies.</summary>
/// <summary>Where an agent's pictures go (AGE-0004): its folder, known at once, and the store's path tokens and Keep whole
/// pictures setting, which read the instance's project list from disk and so are worked out on first use (WOR-0358): read
/// them only off the UI thread. A failed read isn't kept, so the next use tries again.</summary>
public sealed class PictureHome
{
    readonly Lazy<(PathTokens Tokens, bool Full)> _look;

    public PictureHome(string agentFolder, string storeFolder)
        : this(agentFolder, () => (PathTokens.ForStore(storeFolder), AgentPictures.Full(storeFolder))) { }

    public PictureHome(string agentFolder, Func<(PathTokens Tokens, bool Full)> look)
    {
        AgentFolder = agentFolder;
        _look = new(look, LazyThreadSafetyMode.PublicationOnly);
    }

    public string AgentFolder { get; }
    /// <summary>Reads the disk the first time: off the UI thread only.</summary>
    public PathTokens Tokens => _look.Value.Tokens;
    /// <summary>Reads the disk the first time: off the UI thread only.</summary>
    public bool Full => _look.Value.Full;
    /// <summary>Whether <see cref="Tokens"/> and <see cref="Full"/> have been read.</summary>
    public bool Looked => _look.IsValueCreated;
}

/// <summary>A thumbnail of an image a step made; clicking it opens the full image in the system's viewer, where the
/// original is on this machine, else the copy shown.</summary>
public sealed class PreviewImage(StepPicture picture, string file, Bitmap thumb, Func<IShellOpen> shell, string? note = null)
{
    public StepPicture Picture { get; } = picture;
    /// <summary>The file shown: the original, or its copy where the original isn't here.</summary>
    public string File { get; set; } = file;
    public string Path => Picture.Original;
    public Bitmap Thumb { get; } = thumb;
    public string Name { get; } = System.IO.Path.GetFileName(picture.Original);
    /// <summary>The original's path, or what the note says when a copy shows in its place.</summary>
    public string Tip { get; } = note ?? picture.Original;
    public IRelayCommand OpenCommand => new RelayCommand(() =>
    {
        var open = System.IO.File.Exists(Picture.Original) ? Picture.Original : File;
        shell().Open(open);
    });
}

/// <summary>A board's tab above the agents list; a plain click shows only its agents, Ctrl+click adds or removes it. Board null is All.</summary>
public sealed partial class AgentBoardTab(AgentsViewModel agents, string? board) : ObservableObject
{
    public string? Board { get; } = board;
    public string Name => Board ?? "All";
    [ObservableProperty] public partial bool IsShown { get; set; }
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Pick() { var ctrl = agents.TabCtrl; agents.TabCtrl = false; agents.PickBoard(Board, ctrl); }
    /// <summary>The dropdown's +/- (WOR-0270): this board out of view, or back.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Toggle() { if (Board is not null) agents.ToggleBoard(Board); }
    /// <summary>In view, as the dropdown counts it (all boards showing counts every one).</summary>
    [ObservableProperty] public partial bool Showing { get; set; }
    public string Sign => Showing ? "−" : "+";
    partial void OnShowingChanged(bool value) => OnPropertyChanged(nameof(Sign));
}
