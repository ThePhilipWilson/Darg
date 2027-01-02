using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel : ObservableObject, IDisposable
{
    readonly IUiThread Ui;


    public IAgentLauncher? Launcher { get; set; }

    readonly ProjectConfig _project;
    readonly BoardViewModel? _parent;
    IFileWatcher? _watch;
    IUiTimer? _debounce;
    Board? _board;

    public BoardViewModel Root => _parent ?? this;
    public ObservableCollection<BoardViewModel> Rows { get; } = [];
    readonly HashSet<string> _also = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<BoardTab> Tabs { get; } = [];
    public bool TabCtrl { get; set; }
    [ObservableProperty] public partial bool ShowsHeader { get; set; }
    public bool IsExtraRow => _parent is not null;
    [ObservableProperty] public partial double RowHeight { get; set; } = double.NaN;
    public double RowsSpace { get => _rowsSpace; set { if (_rowsSpace == value) return; _rowsSpace = value; FitRows(); } }
    double _rowsSpace;
    Dictionary<string, double>? _heights;

    public Func<string, AgentViewModel?>? AgentFor { get => _parent is null ? field : _parent.AgentFor; set; }
    public Func<string, IReadOnlyList<AgentViewModel>>? CardAgents { get => _parent is null ? field : _parent.CardAgents; set; }
    public Func<string, bool>? QaRunning { get => _parent is null ? field : _parent.QaRunning; set; }
    public Action<Card, string, IReadOnlyList<string>, bool, string?>? WorkOn { get => _parent is null ? field : _parent.WorkOn; set; }
    public CardMaking CardMaking { get => _parent is null ? field : _parent.CardMaking; set; }
    public Action<Card, string>? RunQa { get => _parent is null ? field : _parent.RunQa; set; }
    readonly HashSet<string> _picked = [];
    string? _notice;
    public Func<IReadOnlyList<Flow>>? Flows { get => _parent is null ? field : _parent.Flows; set; }
    public Action<Card, string, Flow, bool>? RunFlow { get => _parent is null ? field : _parent.RunFlow; set; }
    public Action<AgentViewModel>? OpenAgent { get => _parent is null ? field : _parent.OpenAgent; set; }
    public Action<string, string, string, IReadOnlyList<string>>? StartAgent { get => _parent is null ? field : _parent.StartAgent; set; }
    public Action<Card, string>? Improve { get => _parent is null ? field : _parent.Improve; set; }
    public Action<Card, string, string>? Rework { get => _parent is null ? field : _parent.Rework; set; }
    IFileWatcher? _watchBoards;
    readonly IFileWatch _files = DiskFileWatch.Instance;
    public IFileStore FileStore { get; }
    public Action<Card, string>? NeedsAttention { get => _parent is null ? field : _parent.NeedsAttention; set; }
    public Action<Card, string>? EnteredQa { get => _parent is null ? field : _parent.EnteredQa; set; }
    public Action<Card, string>? EnteredDone { get => _parent is null ? field : _parent.EnteredDone; set; }
    readonly ColumnWatch _moves = new();
    readonly MovedWatch _stamps = new();
    Dictionary<string, ColumnSort>? _sorts;

    public ColumnSort SortOf(string key) =>
        (Root._sorts ??= ColumnSorts.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder)).GetValueOrDefault(key, ColumnSort.Manual);

    public void OrderByNumber(ListViewModel list)
    {
        if (Folder is null) return;
        try { BoardStore.OrderByNumber(FileStore, Folder, list.Id); }
        catch (Exception e) { Status = $"Couldn't order {list.Name}: {e.Message}"; return; }
        if (!Sort_IsManual(list)) SetSort(list, ColumnSort.Manual);
        Reload();
    }
    bool Sort_IsManual(ListViewModel list) => SortOf(list.Key).IsManual;

    public void SetSort(ListViewModel list, ColumnSort sort)
    {
        var all = Root._sorts ??= ColumnSorts.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder);
        if (sort.IsManual) all.Remove(list.Key); else all[list.Key] = sort;
        ColumnSorts.Save(FileStore, _project.Id, all, instanceFolder: Services.InstanceFolder);
        Root.ApplyAll();
    }
    Dictionary<string, double>? _widths;

    public double WidthOf(string key) =>
        (Root._widths ??= ColumnWidths.Load(_project.Id, FileStore, instanceFolder: Services.InstanceFolder)).GetValueOrDefault(key, ColumnWidths.Default);

    public void SetWidth(ListViewModel list, double? width, bool save)
    {
        var all = Root._widths ??= ColumnWidths.Load(_project.Id, FileStore, instanceFolder: Services.InstanceFolder);
        if (width is { } w && ColumnWidths.Clamp(w) != ColumnWidths.Default) all[list.Key] = ColumnWidths.Clamp(w);
        else if (!all.Remove(list.Key) && !save) return;
        list.WidthChanged();
        if (save) ColumnWidths.Save(_project.Id, all, FileStore, instanceFolder: Services.InstanceFolder);
    }
    public Func<string, string?>? ReportFor { get => _parent is null ? field : _parent.ReportFor; set; }
    public Action<string>? OpenReport { get => _parent is null ? field : _parent.OpenReport; set; }

    public ObservableCollection<string> Boards { get; } = [];
    public ObservableCollection<ListViewModel> Lists { get; } = [];
    public ObservableCollection<LabelChip> Labels { get; } = [];

    [ObservableProperty] public partial string? SelectedBoard { get; set; }
    [ObservableProperty] public partial string Filter { get; set; } = "";
    [ObservableProperty] public partial bool ShowCompleted { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsNotice), nameof(ShowsRowNotice))] public partial string Status { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsNotice), nameof(ShowsRowNotice))] public partial string CountText { get; set; } = "";
    public bool ShowsNotice => Status.Length > 0 && Status != CountText;
    public bool ShowsRowNotice => ShowsNotice && IsExtraRow;
    [RelayCommand] void DismissNotice() { _notice = null; Status = CountText; }
    public CardEditor? Editor
    {
        get => _editor;
        set
        {
            var old = _editor;
            if (!SetProperty(ref _editor, value)) return;
            OnPropertyChanged(nameof(IsEditing));
            OnEditorChanged(value);
            old?.Dispose();
        }
    }
    CardEditor? _editor;
    public bool IsEditing => Editor is not null;
    [RelayCommand]
    void NewCard()
    {
        var on = ShowingAll ? Rows.FirstOrDefault(r => r.Folder is { } f && f == InboxFolder) ?? this : this;
        if (on.Folder is not null) Root.Editor = new CardEditor(on, null);
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsMaking))] public partial BoardMaker? Maker { get; set; }
    public bool IsMaking => Maker is not null;
    [RelayCommand]
    void NewBoard()
    {
        if (_project.Boards is null) return;
        Editor = null;
        Maker = Maker is null ? new BoardMaker(this, _board?.Columns.Select(c => c.Name) ?? BoardStore.DefaultColumns) : null;
    }
    void OnEditorChanged(CardEditor? value)
    {
        if (value is null) return;
        Maker = null;
        if (value.CardId is { } id) SeeCard(id);
    }

    public string CreateBoard(string name, IEnumerable<string>? columns, string? prefix = null)
    {
        var folder = BoardStore.CreateBoard(FileStore, _project.Boards!, name, columns, prefix);
        if (_watchBoards is null) WatchBoards();
        RefreshBoards();
        SelectedBoard = Path.GetFileName(folder);
        _notice = $"Made the board {SelectedBoard}. Right-click a card on another board to move it here.";
        Apply();
        return folder;
    }

    public void SortIntoBoards(string? hint)
    {
        if (_project.Boards is null || StartAgent is null) return;
        var busy = BoardStore.List(FileStore, _project.Boards)
            .SelectMany(b => BoardStore.ReadCards(FileStore, Path.Combine(_project.Boards, b)))
            .Where(c => AgentFor?.Invoke(c.Id) is not null).Select(c => c.Id).ToList();
        StartAgent(SortPrompt(_project.Name, _project.Boards, BoardStore.List(FileStore, _project.Boards), busy, hint, Core.Projects.Commits.For(_project, _project.Boards), Root._defaultBoard),
            _project.Boards, $"Sort {_project.Name}'s cards into boards", []);
        Maker = null;
    }

    public void WrapUp()
    {
        if (Folder is not { } folder || _board?.Columns.LastOrDefault() is not { } done || StartAgent is null) return;
        var inColumn = _board.Lists.GetValueOrDefault(done.Id) ?? [];
        var busy = inColumn.Where(c => AgentFor?.Invoke(c.Id) is not null).Select(c => c.Id).ToList();
        var cards = Stories.ToWrap(inColumn, busy);
        if (cards.Count == 0) { _notice = $"Nothing in {done.Name} to wrap up: only stories are there."; Apply(); return; }
        var stories = FileStore.DirectoryExists(_project.Docs ?? "") ? Stories.Folder(_project) : null;
        string? reports = ReportStore.FolderFor(_project.Id, instanceFolder: Services.InstanceFolder);
        if (!FileStore.DirectoryExists(reports)) reports = null;
        var planFiles = PlanStore.FolderFor(_project) is { } pf
            ? PlanStore.List(pf, FileStore).Where(p => cards.Any(c => PlanRules.PlanOf([p], c.Id) is not null)).Select(p => p.File).ToList() : [];
        StartAgent(Stories.Prompt(_project.Name, folder, done, cards, inColumn.Where(c => c.IsStory).ToList(), busy, stories, reports,
                _project.ExistingRepos(Services.Files), Core.Projects.Commits.For(_project, folder), stories is null ? null : Core.Projects.Commits.For(_project, stories), planFiles,
                allInDone: inColumn),
            folder, $"Wrap up {_project.Name}'s {done.Name} into stories", stories is null ? [] : [_project.Docs!]);
    }

    public static string SortPrompt(string projectName, string boardsFolder, IReadOnlyList<string> boards, IReadOnlyList<string> busy, string? hint, CommitRule? commits = null, string? defaultBoard = null)
    {
        var lines = new List<string>
        {
            $"Sort the {projectName} project's cards into boards. Its boards are folders in {boardsFolder} (now: {string.Join(", ", boards)}); " +
            "this is your working folder.",
            "",
            "1. Read every card on every board. Skip Completed cards unless they decide a grouping.",
            "2. Work out how best to organise them: a board per story, a handful (usually 2 to 6) that each hold one piece of work " +
            "someone would name in a line and sit down to do together (a feature, an area of the app). Every card goes on exactly one board. " +
            "Keep a board that already fits rather than renaming it. " +
            (StoryBoards.Inbox(boards, defaultBoard) is { } inbox
                ? $"Keep the {inbox} board: it is the inbox, where new cards land before Darg moves each to its story, and it keeps the cards that fit no story."
                : ""),
            "3. Ask me with AskUserQuestion before changing anything. Put the proposal in the question itself, since I may only see " +
            "the question: each board's name, one line on what it holds, and the card IDs going there. Make your proposal the " +
            "first option, marked (Recommended); add one or two real alternatives (fewer boards, or a different cut) and a " +
            "\"Leave the boards as they are\" option.",
            "4. Then make the boards and move the cards, exactly as Darg does:",
            "   - Make a board with the Darg API's new-board command (POST to $DARG_API/new-board with {project, name, columns?, prefix?}), never by writing its folder " +
            "or board.json yourself. Give the columns of the board the cards come from (same names, in order; Backlog and Completed are always there, leave them out) " +
            "and its prefix. A board's name is its folder's name: none of / \\ : * ? \" < > |.",
            "   - Moving a card: move its file from <old board>/items to <new board>/items unchanged (it keeps its ID and file name), " +
            "set its Status line to the column whose name it belongs under (else Backlog), and take its Rank line out, so Darg places it in its new list. " +
            "Never edit a board.json to move a card.",
            "   - Don't renumber, rename or delete any card. If a board ends up empty, leave it and say so; I'll decide.",
            "5. When you stop, list the boards and what moved where. Darg shows the changes as you make them. " +
            (commits is { } rule ? Core.Projects.Commits.Describe(rule, boardsFolder) : "Never commit or push."),
        };
        if (busy.Count > 0)
            lines.AddRange(["", $"Agents are working on {string.Join(", ", busy)} right now: leave those cards on the board they're on (their agents hold the file's path)."]);
        if (hint is { Length: > 0 }) lines.AddRange(["", $"How I'd like it sorted: {hint}"]);
        return string.Join(Environment.NewLine, lines);
    }

    void RefreshBoards()
    {
        var now = BoardOrder.Arrange(ShowingOnDisk(), _order ??= BoardOrder.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder));
        if (SelectedBoard is { } keep && !now.Contains(keep) && Boards.IndexOf(keep) is var was and >= 0) now.Insert(Math.Min(was, now.Count), keep);
        ArrangeBoards(now);
        if (SelectedBoard is null && Boards.Count > 0) SelectedBoard = Boards[0];
        OnPropertyChanged(nameof(OtherBoards));
        OnPropertyChanged(nameof(HasAllTab));
        if (ShowingAll && !HasAllTab) { SetAll(false); return; }
        SyncRows();
    }

    List<string>? _order;

    void ArrangeBoards(IReadOnlyList<string> want)
    {
        if (want.SequenceEqual(Boards)) return;
        foreach (var b in Boards.Except(want).ToList()) Boards.Remove(b);
        for (var i = 0; i < want.Count; i++)
        {
            var at = Boards.IndexOf(want[i]);
            if (at == i) continue;
            if (at < 0) Boards.Insert(i, want[i]); else Boards.Move(at, i);
        }
    }

    public void MoveBoard(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Boards.Count || to >= Boards.Count) return;
        Boards.Move(from, to);
        if (Tabs.Count == Boards.Count) Tabs.Move(from, to);
        KeepOrder();
    }

    [RelayCommand] void SortBoardsByName() => SortBoards(BoardOrder.ByName(Boards), "A to Z");

    [RelayCommand] void SortBoardsByAge() { if (_project.Boards is { } f) SortBoards(BoardOrder.ByAge(FileStore, f, Boards), "oldest first"); }

    void SortBoards(IReadOnlyList<string> order, string how)
    {
        ArrangeBoards(order);
        KeepOrder();
        _notice = $"Boards sorted {how}. Drag a tab to move it.";
        Apply();
    }

    public bool ShowsBoardSort => Boards.Count > 1;

    void KeepOrder()
    {
        _order = [.. Boards];
        BoardOrder.Save(FileStore, _project.Id, _order, instanceFolder: Services.InstanceFolder);
        SyncRows();
    }

    public IReadOnlyList<string> OtherBoards => Root.Boards.Where(b => b != SelectedBoard).ToList();

    void SyncRows()
    {
        if (_parent is not null) return;
        var others = Boards.Where(b => b != SelectedBoard).ToList();
        if (!Boards.SequenceEqual(Tabs.Select(t => t.Name)))
        {
            var had = Tabs.ToDictionary(t => t.Name);
            ListSync.Sync(Tabs, Boards.Select(b => had.GetValueOrDefault(b) ?? new BoardTab(this, b)).ToList());
        }
        foreach (var t in Tabs) t.IsShown = !ShowingAll && (t.Name == SelectedBoard || _also.Contains(t.Name));
        MarkDefault();
        MarkArchive();
        var want = ShowingAll ? others : others.Where(_also.Contains).ToList();
        foreach (var row in Rows.Skip(1).Where(r => !want.Contains(r.SelectedBoard!)).ToList()) { Rows.Remove(row); row.Dispose(); }
        for (var i = 0; i < want.Count; i++)
        {
            var at = Rows.Skip(1).ToList().FindIndex(r => r.SelectedBoard == want[i]);
            if (at == i) continue;
            if (at >= 0) Rows.Move(at + 1, i + 1);
            else
            {
                BoardViewModel? row = new(this, want[i]);
                try { Rows.Insert(i + 1, row); row = null; }
                finally { row?.Dispose(); }
            }
        }
        foreach (var r in Rows) r.ShowsHeader = Rows.Count > 1;
        OnPropertyChanged(nameof(ShowsSectionSplit));
        FitRows();
        SyncLabels();
        ApplyAll();
        Queues?.ShowingChanged();
        SeeAttention();
    }

    public ListViewModel? ListByKey(string key) =>
        Root.Rows.SelectMany(r => r.Lists).Concat(Root._allRow?.Lists ?? []).FirstOrDefault(l => l.Key == key);

    void FitRows()
    {
        var root = Root;
        if (root._rowsSpace <= 0) return;
        if (root._allRow is { } all) all.RowHeight = Math.Max(root._rowsSpace, BoardRowHeights.Min);
        var heights = root._heights ??= BoardRowHeights.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder);
        var fit = BoardRowHeights.Fit(root._rowsSpace,
            root.Rows.Select(r => r.SelectedBoard is { } b && heights.TryGetValue(b, out var h) ? h : (double?)null).ToList());
        for (var i = 0; i < fit.Length; i++) root.Rows[i].RowHeight = fit[i];
    }

    public void ResizeRow(double height, bool save)
    {
        if (SelectedBoard is not { } board) return;
        var root = Root;
        var heights = root._heights ??= BoardRowHeights.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder);
        heights[board] = Math.Max(BoardRowHeights.Min, Math.Round(height));
        FitRows();
        if (save) BoardRowHeights.Save(FileStore, _project.Id, heights, instanceFolder: Services.InstanceFolder);
    }

    [RelayCommand]
    public void ResetRowHeight()
    {
        if (SelectedBoard is not { } board) return;
        var heights = Root._heights ??= BoardRowHeights.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder);
        if (!heights.Remove(board)) return;
        FitRows();
        BoardRowHeights.Save(FileStore, _project.Id, heights, instanceFolder: Services.InstanceFolder);
    }

    public void SetShown(string board, bool shown)
    {
        if (shown ? !_also.Add(board) : !_also.Remove(board)) return;
        ShownBoards.SaveLater(FileStore, _project.Id, _also.Order(StringComparer.OrdinalIgnoreCase), instanceFolder: Services.InstanceFolder);
        SyncRows();
    }

    public void PickBoard(string board, bool additive)
    {
        if (ShowingAll) { SetAll(false); additive = false; }
        if (!additive)
        {
            _also.Clear();
            ShownBoards.SaveLater(FileStore, _project.Id, [], instanceFolder: Services.InstanceFolder);
            if (SelectedBoard == board) SyncRows(); else SelectedBoard = board;
            return;
        }
        if (board == SelectedBoard)
        {
            var next = Boards.FirstOrDefault(_also.Contains);
            if (next is null) return;
            _also.Remove(next);
            ShownBoards.SaveLater(FileStore, _project.Id, _also.Order(StringComparer.OrdinalIgnoreCase), instanceFolder: Services.InstanceFolder);
            SelectedBoard = next;

            return;
        }
        SetShown(board, !_also.Contains(board));
    }

    [RelayCommand]
    void ShowAllBoards()
    {
        foreach (var b in Boards) _also.Add(b);
        ShownBoards.SaveLater(FileStore, _project.Id, _also.Order(StringComparer.OrdinalIgnoreCase), instanceFolder: Services.InstanceFolder);
        SyncRows();
    }

    [RelayCommand]
    void ShowOneBoard()
    {
        _also.Clear();
        ShownBoards.SaveLater(FileStore, _project.Id, [], instanceFolder: Services.InstanceFolder);
        SyncRows();
    }

    [RelayCommand] void HideRow() { if (_parent is not null && SelectedBoard is { } b) _parent.SetShown(b, false); }

    string? _defaultBoard;

    public string? InboxName => StoryBoards.Inbox(BoardOrder.ByName(Root.Boards), Root._defaultBoard);

    public bool OnInbox => !IsAll && Root.Boards.Count > 1 && InboxName is { } inbox && SelectedBoard is { } b
        && b.Equals(inbox, StringComparison.OrdinalIgnoreCase);

    public string? InboxFolder => _project.Boards is null || InboxName is not { } inbox ? Folder : Path.Combine(_project.Boards, inbox);

    public void SetDefaultBoard(string board)
    {
        var root = Root;
        if (!DefaultBoard.Save(FileStore, _project.Id, board, instanceFolder: Services.InstanceFolder)) { root._notice = $"Couldn't keep {board} as the default board."; root.Apply(); return; }
        root._defaultBoard = board;
        root.MarkDefault();
        root._notice = $"{board} is the default board: new cards land there, and stay unless Haiku is sure of their story.";
        root.Apply();
    }

    void MarkDefault()
    {
        var inbox = InboxName;
        foreach (var t in Tabs) t.IsDefault = t.Name.Equals(inbox, StringComparison.OrdinalIgnoreCase);
    }

    public void PlaceLater(string boardFolder, string cardId, Task? after = null)
    {
        if (_project.Boards is not { } boards || Root.Boards.Count < 2 || InboxName is not { } inbox) return;
        if (!string.Equals(Path.GetFullPath(boardFolder).TrimEnd('\\', '/'), Path.GetFullPath(Path.Combine(boards, inbox)).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return;
        var root = Root;
        var archived = ArchivedNow();
        _ = Run();
        async Task Run()
        {
            if (after is not null) { try { await after; } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"BoardViewModel: {swallowed.Message}"); } }
            var to = await StoryBoards.Place(FileStore, boards, inbox, cardId, id => root.AgentFor?.Invoke(id) is not null, leaveOut: archived, launcher: root.Launcher);
            if (to is null) return;
            Ui.Post(() => { root._notice = $"Haiku put {cardId} on {to}"; root.ApplyAll(); });
        }
    }

    public void MoveToBoard(CardViewModel card, string board)
    {
        if (Folder is null || _project.Boards is null) return;
        try { BoardStore.Transfer(FileStore, Folder, Path.Combine(_project.Boards, board), card.Id); }
        catch (Exception e) { _notice = $"Couldn't move {card.Id}: {e.Message}"; Apply(); return; }
        _notice = $"Moved {card.Id} to {board}";
        Reload();
    }
    public void Open(CardViewModel card) => Root.Editor = new CardEditor(this, card);

    public Dictionary<string, string> CardBoards() => AllBoards().CardBoards();

    public Card? CardFromLastRead(string id) => Root._all?.Find(id);

    public bool OpenById(string id)
    {
        if (Show(id) is not { } card) return false;
        card.Board.Open(card);
        return true;
    }

    public CardViewModel? Show(string id)
    {
        foreach (var b in Boards.ToList())
        {
            if (_project.Boards is null) break;
            if (!BoardStore.ReadCards(FileStore, Path.Combine(_project.Boards, b)).Any(c => c.Id == id)) continue;
            var row = Rows.FirstOrDefault(r => r.SelectedBoard == b);
            if (row is null) { SelectedBoard = b; row = this; }
            if (row._board?.AllCards.Any(c => c.Id == id) != true) row.Reload();
            Filter = "";
            foreach (var l in Labels) l.Mode = ChipMode.Off;
            if (!ShowCompleted && row._board?.Lists[Board.Completed].Any(c => c.Id == id) == true) ShowCompleted = true;
            return row.Tiles().FirstOrDefault(c => c.Id == id);
        }
        Status = $"No card {id} on this project's boards.";
        return null;
    }

    public void MarkDone(CardViewModel card)
    {
        if (_board is null) return;
        Move(card, _board.Columns.LastOrDefault()?.Id ?? Board.Completed);
    }

    internal DesktopSeams Services { get; }

    public BoardViewModel(IUiThread ui, ProjectConfig project, IFileStore fileStore, DesktopSeams services, IFileWatch? files = null)
    {
        Ui = ui;
        FileStore = fileStore;
        CardMaking = new CardMaking(fileStore);
        _files = files ?? DiskFileWatch.Instance;
        _project = project;
        Services = services;
        Rows.Add(this);
        foreach (var b in ShownBoards.Load(FileStore, project.Id, instanceFolder: Services.InstanceFolder)) _also.Add(b);
        _defaultBoard = DefaultBoard.Load(FileStore, project.Id, instanceFolder: Services.InstanceFolder);
        foreach (var b in BoardOrder.Arrange(ShowingOnDisk(), _order = BoardOrder.Load(FileStore, project.Id, instanceFolder: Services.InstanceFolder))) Boards.Add(b);
        Boards.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowsBoardSort));
        if (Views.All && Boards.Count > 1) { _allRow = new BoardViewModel(this, all: true); _allRows.Add(_allRow); ShowingAll = true; }
        SelectedBoard = Boards.FirstOrDefault();
        if (Boards.Count == 0) Status = project.Boards is null ? "This project has no boards folder set." : $"No boards in {project.Boards}. + Board makes one.";
        WatchBoards();
        WatchArchived();
        SyncRows();
        _made = true;
    }

    BoardViewModel(BoardViewModel parent, string board)
    {
        Ui = parent.Ui;
        Services = parent.Services;
        FileStore = parent.FileStore;
        _project = parent._project;
        _files = parent._files;
        CardMaking = null!;
        _parent = parent;
        ShowsHeader = true;
        SelectedBoard = board;
    }

    void WatchBoards()
    {
        if (_project.Boards is null || !FileStore.DirectoryExists(_project.Boards)) return;
        IUiTimer t = null!;
        t = Services.Timers.Create(TimeSpan.FromMilliseconds(400), () => { t.Stop(); RefreshBoards(); });
        t.Start();
        _watchBoards?.Dispose();
        _watchBoards = _files.Watch(_project.Boards, "board.json", subfolders: true);
        void Poke() { StallWatch.Shared.Count("Watch.BoardJson"); NoteBoardEvent(); Ui.Post(() => { t.Stop(); t.Start(); }); }
        _watchBoards.Changed += e =>
        {
            if (e.Kind != FileChangeKind.Changed) { Poke(); return; }
            NoteBoardEvent();
            Ui.Post(() => BoardJsonChanged(e.Path));
        };
    }

    partial void OnSelectedBoardChanged(string? value)
    {
        _notice = null;
        OnPropertyChanged(nameof(OtherBoards));
        SplitByState = value is not null && Views.Split.Contains(value);
        LeaveAll();
        Watch();
        Reload();
        SyncRows();
    }
    partial void OnFilterChanged(string value) { _notice = null; ApplyAll(); }
    partial void OnShowCompletedChanged(bool value) { _notice = null; ApplyAll(); }

    void ApplyAll() { foreach (var r in Root.Rows) r.Apply(); }

    int PickedCount => Root.Rows.Sum(r => r._picked.Count);
    public bool HasPicked => PickedCount > 0;
    public string PickedText => PickedCount == 1 ? "1 picked" : $"{PickedCount} picked";
    IEnumerable<CardViewModel> Shown() => Lists.SelectMany(l => l.Cards);
    int ToStart => Root.Rows.Sum(r => r.Tiles().Count(c => c.IsPicked && c.CanStart));
    public string WorkOnPickedText => $"▶ Work on {ToStart}";
    public bool CanWorkOnPicked => ToStart > 0;
    public string ImprovePickedText => $"✦ Improve {ToStart}";

    public void Click(CardViewModel card, Avalonia.Input.KeyModifiers keys)
    {
        const Avalonia.Input.KeyModifiers pick = Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift | Avalonia.Input.KeyModifiers.Meta;
        if (!HasPicked && (keys & pick) == 0) { Open(card); return; }
        Root.Editor = null;
        _notice = null;
        card.IsPicked = !card.IsPicked;
        if (card.IsPicked) _picked.Add(card.Id); else _picked.Remove(card.Id);
        PickedChanged();
    }

    void PickedChanged()
    {
        foreach (var l in Lists) l.PickedChanged();
        var root = Root;
        if (root.ShowingAll && root._allRow is { } all && all != this) foreach (var l in all.Lists) l.PickedChanged();
        root.OnPropertyChanged(nameof(HasPicked));
        root.OnPropertyChanged(nameof(PickedText));
        root.OnPropertyChanged(nameof(WorkOnPickedText));
        root.OnPropertyChanged(nameof(CanWorkOnPicked));
        root.OnPropertyChanged(nameof(ImprovePickedText));
    }

    [RelayCommand]
    void PickAll()
    {
        Root.Editor = null;
        foreach (var r in Root.Rows)
        {
            r._notice = null;
            foreach (var c in r.Shown()) { c.IsPicked = true; r._picked.Add(c.Id); }
            r.PickedChanged();
        }
    }

    public void PickList(ListViewModel list)
    {
        if (list.Cards.Count == 0) return;
        Root.Editor = null;
        _notice = null;
        var pick = !list.AllPicked;
        foreach (var c in list.Cards)
        {
            c.IsPicked = pick;
            if (pick) c.Board._picked.Add(c.Id); else c.Board._picked.Remove(c.Id);
        }
        PickedChanged();
    }

    [RelayCommand]
    public void ClearPicked()
    {
        foreach (var r in Root.Rows)
        {
            foreach (var c in r.Tiles()) c.IsPicked = false;
            r._picked.Clear();
            r.PickedChanged();
        }
    }

    [RelayCommand]
    Task WorkOnPicked() => Batch(WorkOnPickedNow());

    async Task WorkOnPickedNow()
    {
        if (!Root.Rows.Any(r => r.Tiles().Any(c => c.IsPicked && c.CanStart))) return;
        await BlockersFresh(Root.Rows.SelectMany(r => r.Tiles().Where(c => c.IsPicked && c.CanStart).Select(c => c.Card)));
        var picked = Root.Rows.Select(r => (Row: r, Cards: r.Tiles().Where(c => c.IsPicked && c.CanStart).Select(c => c.Card).ToList()))
            .Where(p => p.Cards.Count > 0).ToList();
        if (picked.Count == 0) return;
        var split = picked.Select(p => { var (free, blocked) = p.Row.SplitBlocked(p.Cards, force: false); return (p.Row, Free: free, Blocked: blocked); }).ToList();
        var all = split.SelectMany(p => p.Free).Select(c => c.Id).ToList();
        var moving = new List<Task>();
        foreach (var (row, free, blocked) in split)
        {
            row._picked.Clear();
            if (free.Count > 0) moving.Add(row.WorkOnAll(free, all, blocked: blocked));
            else { row._notice = "Started nothing; " + BlockedStart.LeftOut(blocked); row.Apply(); }
        }
        await Task.WhenAll(moving);
        if (split.Count(p => p.Free.Count > 0) > 1)
        {
            var leftOut = split.SelectMany(p => p.Blocked).ToList();
            Root._notice = $"Started {all.Count} agents on {split.Count(p => p.Free.Count > 0)} boards" + (leftOut.Count > 0 ? "; " + BlockedStart.LeftOut(leftOut) : "");
            Root.Apply();
        }
    }

    [RelayCommand]
    void ImprovePicked()
    {
        var picked = Root.Rows.Select(r => (Row: r, Cards: r.Tiles().Where(c => c.IsPicked && c.CanStart).Select(c => c.Card).ToList()))
            .Where(p => p.Cards.Count > 0).ToList();
        if (picked.Count == 0) return;
        var started = new List<string>();
        using (StallWatch.Shared.Section("Improve picked"))
            foreach (var (row, cards) in picked)
            {
                row._picked.Clear();
                foreach (var card in cards)
                {
                    try { row.StartImprove(card); }
                    catch (Exception e) { Root._notice = $"Improving {Ids(started)}; stopped at {card.Id}: {e.Message}"; ApplyAll(); return; }
                    started.Add(card.Id);
                }
            }
        Root._notice = started.Count == 1 ? $"Improving {started[0]}: its agent is in Agents" : $"Improving {started.Count} cards, an agent each in Agents: {Ids(started)}";
        ApplyAll();
        static string Ids(List<string> ids) => ids.Count == 0 ? "none" : string.Join(", ", ids);
    }

    List<(BoardViewModel Row, List<Card> Cards)> CardsByRow(IReadOnlyList<string> ids) =>
        Root.Rows.Select(r => (Row: r, Cards: r._board is not { } board ? [] : ids
                .Select(id => board.AllCards.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).OfType<Card>()
                .Where(c => AgentFor?.Invoke(c.Id) is null && !r.IsDone(c.Id)).DistinctBy(c => c.Id).ToList()))
            .Where(p => p.Cards.Count > 0).ToList();

    public Task<string> WorkOnCards(IReadOnlyList<string> ids, bool force = false) => Batch(WorkOnCardsNow(ids, force));

    async Task<string> WorkOnCardsNow(IReadOnlyList<string> ids, bool force)
    {
        if (Root._board is null) return "No board is showing.";
        if (Root.CardsByRow(ids).Count == 0) return NoneToStart;
        await BlockersFresh(Root.CardsByRow(ids).SelectMany(p => p.Cards));
        var byRow = Root.CardsByRow(ids);
        if (byRow.Count == 0) return NoneToStart;
        var split = byRow.Select(p => { var (free, blocked) = p.Row.SplitBlocked(p.Cards, force); return (p.Row, Free: free, Blocked: blocked); }).ToList();
        if (split.All(p => p.Free.Count == 0))
            throw new ApiError("Started nothing: " + string.Join(" ", split.SelectMany(p => p.Blocked).Select(b => BlockedStart.Refusal(b.Id, b.Open))));
        var all = split.SelectMany(p => p.Free).Select(c => c.Id).ToList();
        var said = await Task.WhenAll(split.Select(async p =>
        {
            if (p.Free.Count == 0) return "Started nothing on " + p.Row.SelectedBoard + "; " + BlockedStart.LeftOut(p.Blocked);
            var (left, moved) = await p.Row.PlaceFree(p.Free);
            var movedSaid = p.Row.StartMoved(moved);
            if (left.Count == 0) return movedSaid;
            return (movedSaid + " " + await p.Row.WorkOnAll(left, all, blocked: p.Blocked)).Trim();
        }));
        return string.Join(" ", said.Where(x => x.Length > 0));
    }

    const string NoneToStart = "None of those cards is on the board without an agent and outside Done (a card in Done must be moved out first).";

    public string ImproveCards(IReadOnlyList<string> ids)
    {
        if (Root._board is null) return "No board is showing.";
        var byRow = Root.CardsByRow(ids);
        if (byRow.Count == 0) return "None of those cards is on the board without an agent and outside Done (a card in Done must be moved out first).";
        foreach (var (row, cards) in byRow)
            foreach (var card in cards) row.StartImprove(card);
        var started = byRow.SelectMany(p => p.Cards).Select(c => c.Id).ToList();
        Root._notice = started.Count == 1 ? $"Improving {started[0]}: its agent is in Agents" : $"Improving {started.Count} cards, an agent each in Agents: {string.Join(", ", started)}";
        Root.ApplyAll();
        return Root._notice;
    }

    readonly List<Task> _batches = [];

    T Batch<T>(T press) where T : Task
    {
        var batches = Root._batches;
        batches.Add(press);
        _ = press.ContinueWith(_ => Ui.Post(() => batches.Remove(press)), TaskScheduler.Default);
        return press;
    }

    public Task BatchesLanded() => Task.WhenAll(Root._batches.ToArray()).ContinueWith(_ => { }, TaskScheduler.Default);

    async Task<string> WorkOnAll(List<Card> cards, IReadOnlyList<string>? alongside = null, bool bulk = false,
        IReadOnlyList<(string Id, IReadOnlyList<BlockerState> Open)>? blocked = null)
    {
        var started = new List<string>();
        var failed = new List<(string Id, string Why)>();
        var go = new List<Card>();
        foreach (var card in cards)
            if (WorkRefusal(card.Id) is { } busy) failed.Add((card.Id, busy)); else go.Add(card);
        var moves = go.Select(c => (c.Id, To: ToWorking(c))).Where(m => m.To is not null).Select(m => (m.Id, m.To!)).ToList();
        var unmoved = await MoveCards(moves);
        var together = alongside ?? cards.Select(c => c.Id).ToList();
        var made = new List<(string Id, string To)>();
        Root._batching++;
        try
        {
            for (var i = 0; i < go.Count; i++)
            {
                if (i > 0) await Pause();
                var card = go[i];
                using var timing = StallWatch.Shared.Section("Work on picked");
                try { StartWork(card, together.Where(id => id != card.Id).ToList(), show: false, reload: false, useDefaultFlow: true, moves: made); }
                catch (Exception e) { failed.Add((card.Id, e.Message)); continue; }
                if (AgentFor?.Invoke(card.Id) is null) failed.Add((card.Id, "no agent started"));
                else started.Add(card.Id);
            }
        }
        finally { Root._batching--; }
        _notice = bulk || failed.Count > 0 || blocked is { Count: > 0 } ? BulkStart.Summary(BulkStart.Kind.Work, started, failed, blocked)
            : started.Count == 1 ? $"Started an agent on {started[0]}" : $"Started {started.Count} agents: {string.Join(", ", started)}";
        if (unmoved.Count > 0) _notice += "; couldn't move " + string.Join(", ", unmoved);
        var line = _notice;
        await Spread(NextPass);
        return line;
    }

    List<CardViewModel> BulkCards(string listId) => BulkKindOf(listId) switch
    {
        BulkStart.Kind.Work => BulkCandidates(listId).Where(c => OpenBlockers(c.Card).Count == 0).ToList(),
        BulkStart.Kind.Qa => BulkCandidates(listId).Where(c => BusyWhy(c.Id) is null).ToList(),
        _ => BulkCandidates(listId),
    };

    List<(string Id, string Why)> BulkBusy(string listId) =>
        BulkKindOf(listId) != BulkStart.Kind.Qa ? [] : [.. BulkCandidates(listId).Select(c => (c.Id, Why: BusyWhy(c.Id))).Where(b => b.Why is not null).Select(b => (b.Id, b.Why!))];

    string? BusyWhy(string cardId) =>
        AgentFor?.Invoke(cardId) is { } a ? BulkStart.Busy(a.IsLiveOnCard, a.Working, a.InBackground, a.NeedsYou, a.IsPending) : null;

    List<(string Id, IReadOnlyList<BlockerState> Open)> BulkBlocked(string listId) =>
        BulkKindOf(listId) != BulkStart.Kind.Work ? [] : BulkCandidates(listId).Select(c => (c.Id, OpenBlockers(c.Card))).Where(b => b.Item2.Count > 0).ToList();

    List<CardViewModel> BulkCandidates(string listId)
    {
        if (_board is null) return [];
        var kind = BulkKindOf(listId);
        var lists = BulkStart.Sources(listId, _board.Columns);
        return Lists.Where(l => lists.Contains(l.Id)).SelectMany(l => l.Cards)
            .Where(c => kind == BulkStart.Kind.Qa ? c.QaOffered : kind == BulkStart.Kind.Improve ? c.ShowImprove : c.CanStart).DistinctBy(c => c.Id).ToList();
    }

    public BulkStart.Kind BulkKindOf(string listId) => _board is null ? BulkStart.Kind.None : BulkStart.For(listId, _board.Columns);
    public int BulkCount(string listId) => BulkKindOf(listId) == BulkStart.Kind.None ? 0 : BulkCards(listId).Count;
    public int BulkBlockedCount(string listId) => BulkBlocked(listId).Count;
    public int BulkBusyCount(string listId) => BulkBusy(listId).Count;

    public Task<string> StartBulk(BulkStart.Kind kind, bool force = false)
    {
        if (_board is not null && BulkStart.ButtonList(kind, _board.Columns) is { } list) return StartBulk(list, force);
        _notice = kind == BulkStart.Kind.Qa ? "Nothing to QA: this board has no QA column" : "Nothing to start: this board has no column to work in";
        Apply();
        return Task.FromResult(_notice);
    }

    public Task<string> StartBulk(string listId, bool force = false) => Batch(StartBulkNow(listId, force));

    async Task<string> StartBulkNow(string listId, bool force)
    {
        if (BulkKindOf(listId) == BulkStart.Kind.Work) await BlockersFresh(BulkCandidates(listId).Select(c => c.Card));
        var kind = BulkKindOf(listId);
        var cards = (force && kind == BulkStart.Kind.Work ? BulkCandidates(listId) : BulkCards(listId)).Select(c => c.Card).ToList();
        List<(string Id, IReadOnlyList<BlockerState> Open)> blocked = force ? [] : BulkBlocked(listId);
        var busy = BulkBusy(listId);
        if (cards.Count == 0)
        {
            _notice = kind == BulkStart.Kind.Qa
                ? busy.Count > 0 ? "Nothing to QA: " + BulkStart.LeftOutBusy(busy)
                    + (busy.All(b => OtherThanQaOn(b.Id) is null) ? " (Run QA on one to start it anyway)" : "") : "Nothing to QA: every card in QA has a QA agent on it"
                : kind == BulkStart.Kind.Improve ? "Nothing to improve: every thin card here has an agent on it, or none is thin"
                : blocked.Count > 0 ? "Nothing to start: " + BlockedStart.LeftOut(blocked) + " (Work on one to start it anyway)"
                : "Nothing to start: every card here has an agent on it";
            Apply();
            return _notice;
        }
        Root.Editor = null;
        if (kind == BulkStart.Kind.Work)
        {
            var (left, moved) = await PlaceFree(cards);
            var movedSaid = StartMoved(moved);
            if (left.Count == 0) { _notice = movedSaid; Apply(); return movedSaid; }
            return (movedSaid + " " + await WorkOnAll(left, bulk: true, blocked: blocked)).Trim();
        }
        var started = new List<string>();
        var failed = new List<(string Id, string Why)>();
        Root._batching++;
        try
        {
            for (var i = 0; i < cards.Count; i++)
            {
                if (i > 0) await Pause();
                var card = cards[i];
                using var timing = StallWatch.Shared.Section(kind == BulkStart.Kind.Improve ? "Improve all" : "QA run all");
                string? refused = null;
                try { if (kind == BulkStart.Kind.Improve) StartImprove(card); else refused = StartQa(card); }
                catch (Exception e) { failed.Add((card.Id, e.Message)); continue; }
                if (refused is not null) { failed.Add((card.Id, refused)); continue; }
                if (kind == BulkStart.Kind.Improve ? AgentFor?.Invoke(card.Id) is not null : QaRunning?.Invoke(card.Id) == true) started.Add(card.Id);
                else failed.Add((card.Id, kind == BulkStart.Kind.Improve ? "no agent started" : "no QA agent started"));
            }
        }
        finally { Root._batching--; }
        _notice = BulkStart.Summary(kind, started, failed, busy: busy);
        await Spread(NextPass);
        return _notice;
    }

    public string? Folder => SelectedBoard is null || _project.Boards is null ? null : Path.Combine(_project.Boards, SelectedBoard);

    ListViewModel? _held;
    bool _reloadWaiting;
    public void Hold(ListViewModel list)
    {
        if (_held is not null && _held != list) { _held.IsRenaming = false; _held.ConfirmingRemove = false; }
        _held = list;
    }
    public void Release()
    {
        _held = null;
        if (_reloadWaiting) Reload();
    }

    public void SetMinimized(ListViewModel list, bool minimized)
    {
        if (Folder is null) return;
        try { BoardStore.SetMinimized(FileStore, Folder, list.Id, minimized); }
        catch (Exception e) { Status = $"Couldn't {(minimized ? "minimize" : "open")} {list.Name}: {e.Message}"; return; }
        Reload();
    }

    public void Rename(ListViewModel list, string name)
    {
        if (Folder is null) return;
        if (name.Trim() == list.Name) { list.CancelRenameCommand.Execute(null); return; }
        try { BoardStore.RenameColumn(FileStore, Folder, list.Id, name); }
        catch (Exception e) { list.Error = e.Message; return; }
        _notice = null;
        Reload();
    }

    public void RemoveColumn(ListViewModel list)
    {
        if (Folder is null) return;
        int moved;
        try { moved = BoardStore.RemoveColumn(FileStore, Folder, list.Id); }
        catch (Exception e) { list.Error = e.Message; return; }
        _notice = moved == 0 ? $"Removed {list.Name}" : $"Removed {list.Name}; {(moved == 1 ? "its card is" : $"its {moved} cards are")} in the backlog";
        Reload();
    }

    [RelayCommand]
    void AddColumn()
    {
        if (Folder is null || _board is null) return;
        var name = "New column";
        for (var n = 2; _board.Columns.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"New column {n}";
        string id;
        try { id = BoardStore.AddColumn(FileStore, Folder, name, _board.Columns.Count >= 2 ? _board.Columns.Count - 1 : null); }
        catch (Exception e) { Status = $"Couldn't add a column: {e.Message}"; return; }
        _notice = null;
        Reload();
        Lists.FirstOrDefault(l => l.Id == id)?.StartRenameCommand.Execute(null);
    }

    void Changed()
    {
        if (_held is not null) _reloadWaiting = true; else ReloadLater();
    }

    public void AgentGone(string cardId)
    {
        RedrawLater();
        CardAgentChanged(cardId);
    }

    public void CardAgentChanged(string cardId)
    {
        var root = Root;
        root._agentChanged.Add(cardId);
        if (root._agentChangePosted) return;
        root._agentChangePosted = true;
        Ui.Post(root.AgentsChangedPass);
    }

    readonly HashSet<string> _agentChanged = new(StringComparer.OrdinalIgnoreCase);
    bool _agentChangePosted;

    void AgentsChangedPass()
    {
        _agentChangePosted = false;
        if (_disposed || _agentChanged.Count == 0) return;
        var ids = _agentChanged.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _agentChanged.Clear();
        MarkNeeds();
        if (Editor is { } e && e.CardId is { } open && ids.Contains(open)) e.AgentChanged();
        if (_all?.Boards.Any(b => b.AllCards.Any(c => c.Blocked is not null && ids.Contains(c.Id))) == true)
            SweepWaits();
    }

    public void Reload()
    {
        if (_held is not null) { _held.IsRenaming = false; _held.ConfirmingRemove = false; _held = null; }
        _reloadWaiting = false;
        if (Folder is null) return;
        using (StallWatch.Shared.Section("Board.Reload (click)"))
        {
            _gen++;
            try
            {
                using var loading = StallWatch.Shared.Section("BoardStore.Load");
                _board = ReadBoard(Folder);
            }
            catch (Exception e) { Status = $"Couldn't read the board: {e.Message}"; return; }
            BlockersRead();
            NoticeAttention();
            if (Root.SyncLabels()) ApplyAll(); else { Apply(); RedrawBlockedRows(); }
            Root.Editor?.RefreshSendBack();
        }
        ReloadLater();
    }

    bool SyncLabels()
    {
        var names = Rows.Where(r => r._board is not null).SelectMany(r => r._board!.AllCards).SelectMany(c => c.Labels)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.SequenceEqual(Labels.Select(l => l.Name))) return false;
        var was = Labels.ToDictionary(l => l.Name, l => l.Mode, StringComparer.OrdinalIgnoreCase);
        foreach (var chip in Labels) chip.Changed -= ApplyAll;
        Labels.Clear();
        foreach (var name in names)
        {
            var chip = new LabelChip(name) { Mode = was.GetValueOrDefault(name) };
            chip.Changed += ApplyAll;
            Labels.Add(chip);
        }
        return true;
    }

    public event Action? Reloaded;

    public IReadOnlyList<(string Column, Card Card)> InProgress()
    {
        if (_board is null || _board.Columns.Count < 3) return [];
        return _board.Columns.Skip(1).SkipLast(1)
            .SelectMany(col => _board.Lists.TryGetValue(col.Id, out var cards) ? cards.Select(c => (col.Name, c)) : [])
            .ToList();
    }

    public IReadOnlyList<(string Name, int Count)> ColumnCounts() => _board is null ? []
        : _board.ListOrder().Select(l => (l.Name, _board.Lists.TryGetValue(l.Id, out var cards) ? cards.Count : 0)).ToList();

    public IReadOnlyList<Column> Columns => _board?.Columns ?? [];

    public List<(Card Card, string File)> DoneCards(bool completedToo = false) => AllBoards().DoneCards(completedToo);

    public IReadOnlySet<string> DoneCardIds() => AllBoards().DoneCardIds();

    public bool StillWorked(string cardId) => AllBoards().StillWorked(cardId);

    public bool IsDone(string cardId)
    {
        if (_board is null) return false;
        var lists = new[] { Board.Completed, _board.Columns.LastOrDefault()?.Id };
        return lists.Any(list => list is not null && _board.Lists.TryGetValue(list, out var cards) && cards.Any(c => c.Id == cardId));
    }

    string? _shape;

    void Apply()
    {
        if (_board is null) return;
        using var timing = StallWatch.Shared.Section("Board.Apply");
        var root = Root;
        var words = root.Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var (any, all) = LabelChip.Picked(root.Labels);
        bool Keep(Card c) =>
            LabelFilter.Matches(c.Labels, any, all) &&
            words.All(w => c.Id.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
                           || c.Description.Contains(w, StringComparison.OrdinalIgnoreCase));
        var targets = _board.ListOrder().Where(l => l.Id != Board.Unsorted).Select(l => (l.Id, l.Name)).ToList();
        var shape = string.Join("\n", targets.Select(t => $"{t.Id}={t.Name}")) + "\n" + string.Join(",", OtherBoards) + "\n"
                    + string.Join(",", FlowList().Select(f => f.Name)) + "\n" + _board.Columns.LastOrDefault()?.Id;
        var reuse = shape == _shape;
        _shape = shape;
        var oldCards = new Dictionary<string, CardViewModel>();
        var oldLists = new Dictionary<string, ListViewModel>();
        if (reuse)
        {
            foreach (var l in Lists) { oldLists.TryAdd(l.Id, l); foreach (var c in l.Cards) oldCards.TryAdd(c.Id, c); }
            foreach (var c in _lane.Values) oldCards.TryAdd(c.Id, c);
        }
        var used = new HashSet<CardViewModel>();
        CardViewModel ViewOf(Card c)
        {
            var agent = AgentFor?.Invoke(c.Id);
            var blockers = BlockersFor(c);
            var same = SameIdChipsFor(c);
            var vm = oldCards.TryGetValue(c.Id, out var old) && old.Agent == agent && old.QaWasRunning == (QaRunning?.Invoke(c.Id) == true) && old.Card.SameAs(c)
                     && old.BlockersKey == CardViewModel.KeyOf(blockers) && old.SameIdKey == CardViewModel.KeyOf(same) && old.QueueKey == QueueKeyFor(c.Id) && used.Add(old)
                ? old : new CardViewModel(c, targets, this, agent, blockers) { SameIdChips = same };
            vm.IsPicked = _picked.Contains(c.Id);
            vm.ShowsBoard = root.ShowingAll;
            vm.BlockedAsk = _asking is { } ask && ask.Id == c.Id ? ask.Text : null;
            return vm;
        }
        var lists = new List<ListViewModel>();
        var total = 0;
        var queues = Queues;
        var lane = new Dictionary<string, CardViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in _board.ListOrder())
        {
            var inList = _board.Lists[id];
            var queued = queues is null ? 0 : inList.Count(c => queues.Has(c.Id));
            if (queued > 0)
                foreach (var c in inList.Where(c => queues!.Has(c.Id))) lane.TryAdd(c.Id, ViewOf(c));
            if (id == Board.Completed && !root.ShowCompleted) continue;
            var cards = SortOf(SelectedBoard + "/" + id).Apply(inList.Where(c => (queued == 0 || !queues!.Has(c.Id)) && Keep(c))).Select(ViewOf).ToList();
            total += cards.Count;
            var minimized = _board.Minimized.Contains(id);
            if (oldLists.TryGetValue(id, out var list) && list.Name == name && list.IsMinimized == minimized) list.Show(cards, inList.Count - queued);
            else list = new ListViewModel(this, id, name, cards, inList.Count - queued, minimized);
            list.Kind = BoardLayouts.KindOf(_board, id);
            List<CardViewModel> ghosts = queued == 0 ? [] : SortOf(SelectedBoard + "/" + id).Apply(inList.Where(c => queues!.Has(c.Id) && Keep(c)))
                .Select(c => lane.GetValueOrDefault(c.Id)).OfType<CardViewModel>().ToList();
            list.ShowGhosts(ghosts);
            lists.Add(list);
        }
        ListSync.Sync(Lists, lists);
        _lane = lane;
        _picked.IntersectWith(Tiles().Select(c => c.Id));
        PickedChanged();
        foreach (var l in Lists) { l.BulkChanged(); l.SortChanged(); l.Regroup(); }
        CountText = $"{total} of {_board.AllCards.Count()} cards";
        Status = _notice ?? SameIdsText() ?? CountText;
        BuildMerged();
        queues?.TilesChanged();
    }

    Dictionary<string, CardViewModel> _lane = new(StringComparer.OrdinalIgnoreCase);

    public CardViewModel? LaneTile(string id) => Root.Rows.Select(r => r._lane.GetValueOrDefault(id)).FirstOrDefault(t => t is not null);

    IEnumerable<CardViewModel> Tiles() => Lists.SelectMany(l => l.Cards).Concat(_lane.Values);

    public Task StartWork(CardViewModel card, bool force = false)
    {
        if (OnInbox && !InQa(card.Card) && WorkRefusal(card.Id) is null) return CategoriseThenStart(card, force);
        return StartWorkHere(card, force);
    }

    Task StartWorkHere(CardViewModel card, bool force)
    {
        if (!force && card.Card.HasBlockers && !InQa(card.Card) && WorkRefusal(card.Id) is null
            && BlockersFresh([card.Card]) is { IsCompleted: false } reading)
            return StartWorkFresh(card, reading);
        return StartWorkNow(card, force);
    }

    async Task StartWorkFresh(CardViewModel card, Task reading)
    {
        await reading;
        await StartWorkNow(card, force: false);
    }

    Task StartWorkNow(CardViewModel card, bool force)
    {
        if (WorkRefusal(card.Id) is { } busy) { _notice = busy; Apply(); return Task.CompletedTask; }
        if (!force && !InQa(card.Card) && OpenBlockers(card.Card) is { Count: > 0 } open)
        {
            _asking = (card.Id, BlockedStart.Question(open));
            card.BlockedAsk = _asking.Value.Text;
            return Task.CompletedTask;
        }
        if (_asking?.Id == card.Id) _asking = null;
        card.BlockedAsk = null;
        return Batch(WorkOnAll([card.Card]));
    }

    (string Id, string Text)? _asking;
    public void CancelBlocked(CardViewModel card)
    {
        if (_asking?.Id == card.Id) _asking = null;
        card.BlockedAsk = null;
    }

    public IReadOnlyList<BlockerState> OpenBlockers(Card card) => card.HasBlockers ? Blockers.Open(card, BlockIndex()) : [];

    public async Task<IReadOnlyList<BlockerState>> OpenBlockersFresh(Card card)
    {
        if (!card.HasBlockers) return [];
        await BlockersFresh([card]);
        return OpenBlockers(card);
    }

    (List<Card> Free, List<(string Id, IReadOnlyList<BlockerState> Open)> Blocked) SplitBlocked(IEnumerable<Card> cards, bool force)
    {
        var free = new List<Card>();
        var blocked = new List<(string Id, IReadOnlyList<BlockerState> Open)>();
        foreach (var card in cards)
            if (!force && OpenBlockers(card) is { Count: > 0 } open) blocked.Add((card.Id, open));
            else free.Add(card);
        return (free, blocked);
    }

    void NoticeAttention()
    {
        if (_board is null || Folder is null) return;
        var moves = _moves.Read(Folder, _board);
        string File(Card c) => Path.GetFullPath(Path.Combine(Folder, "items", c.File));
        foreach (var c in moves.Attention) NeedsAttention?.Invoke(c, File(c));
        foreach (var c in moves.Qa) EnteredQa?.Invoke(c, File(c));
        foreach (var c in moves.Done) EnteredDone?.Invoke(c, File(c));
    }

    public bool InAttention(Card card) =>
        _board is not null && AttentionColumn.Find(_board.Columns) is { } a && BoardStore.PlaceOf(card.Status, _board.Columns) == BoardStore.PlaceOf(a, _board.Columns);

    public bool HasAttentionColumn => _board is not null && AttentionColumn.Find(_board.Columns) is not null;

    public string? MoveToAttention(string cardId, string why = "")
    {
        if (_board is null || AttentionColumn.Find(_board.Columns) is not { } name || _board.Columns.FirstOrDefault(c => c.Name == name) is not { } col) return "This board has no For Human Attention column.";
        if (why.Trim().Length > 0 && Folder is not null && _board.AllCards.FirstOrDefault(c => c.Id == cardId) is { } card)
        {
            try { QaNotes.Add(Path.GetFullPath(Path.Combine(Folder, "items", card.File)), why, Services.Clock.GetLocalNow().DateTime, QaNotes.AttentionHeading, FileStore); }
            catch (Exception e) { return $"Couldn't write the reason into the card: {e.Message}"; }
        }
        Move(cardId, col.Id);
        return null;
    }

    public string? ToAttentionById(string cardId)
    {
        foreach (var row in Root.Rows)
            if (row._board?.AllCards.Any(c => c.Id == cardId) == true) return row.MoveToAttention(cardId);
        return Show(cardId) is { } shown ? shown.Board.MoveToAttention(cardId) : $"No card {cardId} on this project's boards.";
    }

    public Action<string>? Approved { get; set; }

    public string? Approve(string cardId)
    {
        foreach (var row in Root.Rows)
            if (row._board?.AllCards.FirstOrDefault(c => c.Id == cardId) is { } card && row._board.Columns.LastOrDefault() is { } done)
            {
                row.Move(card.Id, done.Id);
                return null;
            }
        return $"No card {cardId} on this project's boards.";
    }

    public string? SendBackById(string cardId, string notes)
    {
        foreach (var row in Root.Rows)
            if (row._board?.AllCards.Any(c => c.Id == cardId) == true && row.Tiles().FirstOrDefault(c => c.Id == cardId) is { } vm)
                return row.SendBack(vm, notes);
        return $"{cardId} isn't on a board that's showing; open its board first.";
    }

    public Action<Card, string, CardDecision, string, string>? DecisionToAgent { get => _parent is null ? field : _parent.DecisionToAgent; set; }
    public Func<Card, CardDecision, string?>? DecisionRefusal { get => _parent is null ? field : _parent.DecisionRefusal; set; }

    public Func<Card, string, string, string?>? DecisionRun { get => _parent is null ? field : _parent.DecisionRun; set; }

    public Action<string, string, string>? DecisionSettled { get => _parent is null ? field : _parent.DecisionSettled; set; }

    public CardDecision? DecisionOf(Card card)
    {
        if (Folder is null) return null;
        try { return CardFileCache.Of(FileStore, Path.GetFullPath(Path.Combine(Folder, "items", card.File)), t => CardDecision.Read(t) is { Valid: true } d ? d : null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public IReadOnlyList<(Card Card, CardDecision Decision)> OpenDecisions() =>
        Root.Rows.Where(r => r._board is not null).SelectMany(r => r._board!.AllCards.Where(r.InAttention)
                .Select(c => (Card: c, Decision: r.DecisionOf(c))))
            .Where(x => x.Decision is not null).Select(x => (x.Card, x.Decision!)).DistinctBy(x => x.Card.Id).ToList();

    public static CardDecision Fallback(Card card) => new($"Is {card.Id} right as it stands?",
        [new("Approve", "Move it to done.", DecisionAction.Done, false), new("Send back", "Say what's wrong in the notes.", DecisionAction.Back, false)], "", "");

    public string? Decide(string cardId, string answer, string notes)
    {
        foreach (var row in Root.Rows)
            if (row._board?.AllCards.FirstOrDefault(c => c.Id == cardId) is { } card && row.Folder is { } folder)
                return row.DecideOn(card, Path.GetFullPath(Path.Combine(folder, "items", card.File)), answer, notes);
        return $"No card {cardId} on the boards showing.";
    }

    string? DecideOn(Card card, string file, string answer, string notes)
    {
        if (_board is null) return "The board isn't loaded.";
        if (!InAttention(card)) return $"{card.Id} isn't in {AttentionColumn.Find(_board.Columns) ?? BoardStore.AttentionName} ({card.Status}).";
        if (answer.Trim().Length == 0) return "Pick an option or type an answer.";
        var recorded = DecisionOf(card);
        var decision = recorded ?? Fallback(card);
        var option = decision.OptionFor(answer);
        var label = option?.Label ?? answer.Trim();
        var action = option?.Action ?? DecisionAction.Agent;
        if (recorded is null && option is null) { action = DecisionAction.Back; notes = (answer.Trim() + Environment.NewLine + notes).Trim(); label = "Send back"; }
        if (action == DecisionAction.Stay)
        {
            _notice = $"{card.Id} stays in {card.Status}: {label}";
            Apply();
            return null;
        }
        var asking = CardAgents?.Invoke(card.Id).Where(a => a.AsksQuestion).ToList() ?? [];
        if (action == DecisionAction.Back && HolderOf(card.Id, asking) is not null) action = DecisionAction.Agent;
        if (action == DecisionAction.Back && recorded is null && notes.Trim().Length == 0) return "Say what's wrong first: the agent works from your notes.";
        if ((action == DecisionAction.Back && Rework is null) || (action == DecisionAction.Agent && DecisionToAgent is null)) return "This board can't start agents.";
        if (action == DecisionAction.Agent && DecisionRefusal?.Invoke(card, decision) is { } refused) return refused;
        if (action == DecisionAction.Run && DecisionRun is null) return "This board can't run that.";
        if (action == DecisionAction.Run && DecisionRun!(card, file, label) is { } failed) return failed;
        var answeredAt = Services.Clock.GetLocalNow().DateTime;
        try { if (recorded is not null && HeldFile.Retry(() => CardDecision.Answer(FileStore, file, label, notes, answeredAt), HeldFile.ClickWait) is null) return $"Couldn't find {card.Id}'s Decision section to write the answer into, so nothing moved."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't write the answer into the card: {e.Message}"; }
        var done = action switch
        {
            DecisionAction.Done => "Darg has approved the card and moved it to done.",
            DecisionAction.Back => "Darg has sent the card back with my notes and started an agent to rework it.",
            _ => "My answer comes to you as my next message once this turn ends.",
        };
        void SettleAsks()
        {
            foreach (var a in asking)
                a.SettleQuestions($"{label} (on the card)",
                    $"I answered this on {card.Id}'s card in Darg instead: {label}." + (notes.Trim().Length > 0 ? $" Notes: {notes.Trim()}" : "") +
                    $" {done} Don't act on it yourself and change nothing: end this turn now.");
        }
        switch (action)
        {
            case DecisionAction.Run:
                if (Approve(card.Id) is { } ranError) return ranError;
                DecisionSettled?.Invoke(card.Id, DecisionReport.Answered, label);
                return null;
            case DecisionAction.Done:
                if (Approve(card.Id) is { } error) return error;
                SettleAsks();
                DecisionSettled?.Invoke(card.Id, DecisionReport.Approved, notes);
                return null;
            case DecisionAction.Back:
                var why = recorded is null ? notes : $"{decision.Question} I picked: {label}." + (notes.Trim().Length > 0 ? " " + notes.Trim() : "");
                if (SendBackCard(card, why, asking) is { } sendError) return sendError;
                SettleAsks();
                DecisionSettled?.Invoke(card.Id, DecisionReport.SentBack, why);
                return null;
            default:
                SettleAsks();
                DecisionToAgent!(card, file, decision, label, notes);
                DecisionSettled?.Invoke(card.Id, DecisionReport.Answered, (label + ". " + notes.Trim()).Trim());
                _notice = $"{card.Id}: you picked {label}";
                var working = _board.Columns.FirstOrDefault(c => c.Name.Equals("In Progress", StringComparison.OrdinalIgnoreCase)) ?? _board.Columns.FirstOrDefault();
                if (working is not null && BoardStore.PlaceOf(card.Status, _board.Columns) != working.Id) Move(card.Id, working.Id);
                else Reload();
                return null;
        }
    }

    public bool InQa(Card card) =>
        _board is not null && BoardColumns.Qa(_board.Columns) is { } qa && BoardStore.PlaceOf(card.Status, _board.Columns) == BoardStore.PlaceOf(qa, _board.Columns);

    public bool InRework(Card card) =>
        _board is not null && BoardColumns.Rework(_board.Columns) is { } r && BoardStore.PlaceOf(card.Status, _board.Columns) == BoardStore.PlaceOf(r, _board.Columns);

    public bool CardInQa(string cardId) =>
        Root.Rows.Any(r => r._board?.AllCards.FirstOrDefault(c => c.Id == cardId) is { } c && r.InQa(c));

    public bool CardInAttention(string cardId) =>
        Root.Rows.Any(r => r._board?.AllCards.FirstOrDefault(c => c.Id == cardId) is { } c && r.InAttention(c));

    public string? SendBack(CardViewModel card, string notes) => SendBackCard(card.Card, notes);

    AgentViewModel? HolderOf(string cardId, IReadOnlyCollection<AgentViewModel> besides) =>
        besides.Count == 0 || CardAgents is null ? AgentFor?.Invoke(cardId)
            : CardAgents(cardId).FirstOrDefault(a => a.IsLiveOnCard && !besides.Contains(a));

    string? SendBackCard(Card card, string notes, IReadOnlyCollection<AgentViewModel>? besides = null)
    {
        if (Folder is null || _board is null || Rework is null) return "This board can't start agents.";
        if (notes.Trim().Length == 0) return "Say what's wrong first: the agent works from your notes.";
        if (HolderOf(card.Id, besides ?? []) is not null) return $"{card.Id} already has an agent.";
        var file = Path.GetFullPath(Path.Combine(Folder, "items", card.File));
        var now = Services.Clock.GetLocalNow().DateTime;
        try { HeldFile.Retry(() => QaNotes.Add(file, notes, now, FileStore), HeldFile.ClickWait); }
        catch (Exception e) { return $"Couldn't write the notes into the card: {e.Message}"; }
        Rework(card, file, notes);
        _notice = $"Sent {card.Id} back with your notes";
        var working = _board.Columns.FirstOrDefault(c => c.Name.Equals("In Progress", StringComparison.OrdinalIgnoreCase)) ?? _board.Columns.FirstOrDefault();
        if (working is not null && BoardStore.PlaceOf(card.Status, _board.Columns) != working.Id) Move(card.Id, working.Id, wait: HeldFile.ClickWait);
        else Reload();
        return null;
    }

    public async Task<bool> StartNewCard(string title, string description, string repo)
    {
        if (Folder is null || !FileStore.Exists(Path.Combine(Folder, "board.json"))) return false;
        Card card;
        try { card = await CardMaking.Create(Folder, title, description, [$"repo:{Path.GetFileName(repo.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}"]); }
        catch (Exception e) { Status = $"Couldn't make the card: {e.Message}"; return false; }
        Reload();
        StartWork(card, [], show: false, reload: true);
        return true;
    }

    void StartWork(Card card, IReadOnlyList<string> alongside, bool show, bool reload, string? profile = null, bool useDefaultFlow = false,
        List<(string Id, string To)>? moves = null)
    {
        if (Folder is null || _board is null || WorkOn is null) return;
        if (WorkRefusal(card.Id) is { } busy) throw new InvalidOperationException(busy);
        if (useDefaultFlow && profile is null && RunFlow is not null && !InQa(card) && !InRework(card)
            && FlowStore.DefaultName(_project.DefaultFlow) is { } name
            && FlowList().FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } flow)
        {
            StartFlow(card, flow, show: false, moves);
            return;
        }
        using var timing = StallWatch.Shared.Section("StartWork");
        WorkOn(card, Path.GetFullPath(Path.Combine(Folder, "items", card.File)), alongside, show, profile);
        if (ToWorking(card) is { } to)
        {
            if (moves is not null) moves.Add((card.Id, to));
            else Move(card.Id, to, reload: reload);
        }
        else if (reload && moves is null) Reload();
    }

    string? ToWorking(Card card)
    {
        if (_board is null) return null;
        var working = _board.Columns.FirstOrDefault(c => c.Name.Equals("In Progress", StringComparison.OrdinalIgnoreCase)) ?? _board.Columns.FirstOrDefault();
        var place = BoardStore.PlaceOf(card.Status, _board.Columns);
        return working is not null && (place == Board.Backlog || place == _board.Columns[0].Id) && place != working.Id ? working.Id : null;
    }

    async Task<List<string>> MoveCards(List<(string Id, string To)> moves)
    {
        if (Folder is not { } folder || moves.Count == 0) return [];
        return await Task.Run(() =>
        {
            var bad = new List<string>();
            foreach (var (id, to) in moves)
            {
                try { BoardStore.Move(FileStore, folder, id, to); }
                catch (Exception e) { bad.Add($"{id} ({e.Message})"); }
            }
            return bad;
        });
    }

    public string? StartQa(CardViewModel card)
    {
        if (StartQa(card.Card) is not { } why) return null;
        _notice = why;
        Apply();
        return why;
    }

    string? StartQa(Card card)
    {
        if (Folder is null || RunQa is null) return "This board can't start agents.";
        if (QaRefusal(card.Id) is { } why) return why;
        if (Root.Editor?.CardId == card.Id) Root.Editor = null;
        RunQa(card, Path.GetFullPath(Path.Combine(Folder, "items", card.File)));
        return null;
    }

    IReadOnlyList<AgentViewModel> LiveOn(string cardId) =>
        CardAgents is { } all ? [.. all(cardId).Where(a => a.IsLiveOnCard)] : AgentFor?.Invoke(cardId) is { } a ? [a] : [];

    static string Named(AgentViewModel a) => $"\"{a.Name}\" (id {a.Id}, {a.StateText})";

    public AgentViewModel? OtherThanQaOn(string cardId) => LiveOn(cardId).FirstOrDefault(a => a.Purpose != AgentPurposes.Qa);

    public string? QaRefusal(string cardId)
    {
        if (OtherThanQaOn(cardId) is { } other) return $"{cardId} has an agent on it: {Named(other)}. Run QA once it has finished.";
        if (QaRunning?.Invoke(cardId) == true)
            return LiveOn(cardId).FirstOrDefault(a => a.Purpose == AgentPurposes.Qa) is { } qa
                ? $"{cardId} already has a QA agent on it: {Named(qa)}." : $"{cardId} already has a QA agent on it.";
        return null;
    }

    public string? WorkRefusal(string cardId)
    {
        var live = LiveOn(cardId);
        if (live.FirstOrDefault(a => a.Purpose == AgentPurposes.Qa) is { } qa) return $"{cardId} has a QA agent on it: {Named(qa)}. Work on it once QA has finished.";
        return live.FirstOrDefault() is { } any ? $"{cardId} already has an agent: {Named(any)}." : null;
    }

    public void StartImprove(CardViewModel card) => StartImprove(card.Card);

    void StartImprove(Card card)
    {
        if (Folder is null || Improve is null) return;
        if (AgentFor?.Invoke(card.Id) is not null) return;
        if (Root.Editor?.CardId == card.Id) Root.Editor = null;
        Improve(card, Path.GetFullPath(Path.Combine(Folder, "items", card.File)));
    }

    public void StartFlow(CardViewModel card, Flow flow) => StartFlow(card.Card, flow, show: true);

    void StartFlow(Card card, Flow flow, bool show, List<(string Id, string To)>? moves = null)
    {
        if (Folder is null || _board is null || RunFlow is null) return;
        if (WorkRefusal(card.Id) is { } busy)
        {
            if (moves is not null) throw new InvalidOperationException(busy);
            _notice = busy; Apply(); return;
        }
        RunFlow(card, Path.GetFullPath(Path.Combine(Folder, "items", card.File)), flow, show);
        if (ToWorking(card) is { } to)
        {
            if (moves is not null) moves.Add((card.Id, to));
            else Move(card.Id, to);
        }
        else if (moves is null) Reload();
    }

    internal IReadOnlyList<Flow> FlowList() => Flows?.Invoke() ?? [];

    public void Move(CardViewModel card, string toList, string? beforeId = null) => Move(card.Card.Id, toList, beforeId);

    public IReadOnlyList<CardViewModel> Carried(CardViewModel card) =>
        !card.IsPicked ? [card] : (Root.ShowingAll ? Root.Rows.SelectMany(r => r.Tiles()) : Tiles()).Where(c => c.IsPicked).ToList();

    public void Drop(IReadOnlyList<CardViewModel> cards, ListViewModel list, string? beforeId)
    {
        if (IsAll) { DropMerged(cards, list, beforeId); return; }
        if (!list.Sort.IsManual && cards.All(c => c.Board == this && BoardStore.PlaceOf(c.Card.Status, _board!.Columns) == list.Id))
        {
            _notice = $"{list.Name} is sorted ({list.SortText}): choose Manual in its menu to drag cards into an order.";
            Apply();
            return;
        }
        if (cards.All(c => c.Board == this)) { Move(cards, list.Id, beforeId); return; }
        if (Folder is null) return;
        var moved = new List<string>();
        var stayed = new List<string>();
        foreach (var c in cards)
        {
            try
            {
                if (c.Board != this)
                {
                    if (c.Board.Folder is not { } from || AgentFor?.Invoke(c.Id) is not null) { stayed.Add(c.Id); continue; }
                    BoardStore.Transfer(FileStore, from, Folder, c.Id);
                    moved.Add(c.Id);
                }
                BoardStore.Move(FileStore, Folder, c.Id, list.Id, beforeId);
            }
            catch (Exception e) { stayed.Add($"{c.Id} ({e.Message})"); }
        }
        foreach (var from in cards.Select(c => c.Board).Distinct().Where(b => b != this)) from.Reload();
        _notice = stayed.Count > 0 ? $"Moved {moved.Count} to {SelectedBoard}; left {string.Join(", ", stayed)} where it was (an agent holds it)"
            : moved.Count == 1 ? $"Moved {moved[0]} to {SelectedBoard}" : $"Moved {moved.Count} cards to {SelectedBoard}";
        Reload();
    }

    public void Move(IReadOnlyList<CardViewModel> cards, string toList, string? beforeId = null)
    {
        if (cards.Count == 1) { Move(cards[0], toList, beforeId); return; }
        if (Folder is null || cards.Count == 0) return;
        foreach (var c in cards)
        {
            try { BoardStore.Move(FileStore, Folder, c.Card.Id, toList, beforeId); }
            catch (Exception e) { _notice = $"Couldn't move {c.Card.Id}: {e.Message}"; break; }
        }
        Reload();
        _notice = null;
    }

    void Move(string id, string toList, string? beforeId = null, bool reload = true, TimeSpan wait = default)
    {
        if (Folder is null) return;
        try
        {
            using var timing = StallWatch.Shared.Section("BoardStore.Move");
            HeldFile.Retry(() => BoardStore.Move(FileStore, Folder, id, toList, beforeId), wait);
        }
        catch (Exception e) { Status = $"Couldn't move {id}: {e.Message}"; return; }
        if (reload) Reload();
    }

    void Watch()
    {
        _watch?.Dispose();
        if (Folder is null || !FileStore.DirectoryExists(Folder)) return;
        _debounce ??= Services.Timers.Create(TimeSpan.FromMilliseconds(300), () => { _debounce!.Stop(); Changed(); });
        _watch = _files.Watch(Folder, subfolders: true);
        void Poke() { StallWatch.Shared.Count("Watch.Board"); Ui.Post(() => { _debounce.Stop(); _debounce.Start(); }); }
        _watch.Changed += e => { if (e.Kind == FileChangeKind.Changed && _stamps.Wrote(FileStore, e.Path)) StallWatch.Shared.Count("Watch.Board own"); else Poke(); };
    }

    public void ReloadAll()
    {
        if (Root._batching > 0) return;
        ApplyAll();
        ReloadLater();
    }

    int _batching;


    public static TimeSpan FramePause { get; set; } = TimeSpan.FromMilliseconds(1);

    public static int SpreadPerFrame { get; set; } = 3;

    Task Pause() => Task.Delay(FramePause, Services.Clock);
    int _spreadLeft = -1;
    bool _spreadMore;

    internal IReadOnlyList<CardViewModel> SpreadCut(IReadOnlyCollection<CardViewModel> now, IReadOnlyList<CardViewModel> want)
    {
        var root = Root;
        if (root._spreadLeft < 0) return want;
        var have = new HashSet<CardViewModel>(now);
        var fresh = want.Count(c => !have.Contains(c));
        if (fresh <= root._spreadLeft) { root._spreadLeft -= fresh; return want; }
        var allow = root._spreadLeft;
        root._spreadLeft = 0;
        root._spreadMore = true;
        var cut = new List<CardViewModel>();
        foreach (var c in want)
            if (have.Contains(c) || allow-- > 0) cut.Add(c);
        return cut;
    }

    async Task Spread(Func<Task> redraw)
    {
        var root = Root;
        root._spreadMore = false;
        root._spreadLeft = SpreadPerFrame;
        try
        {
            await redraw();
            for (var frames = 0; root._spreadMore && !root._disposed && frames < 100; frames++)
            {
                await Pause();
                root._spreadMore = false;
                root._spreadLeft = SpreadPerFrame;
                using (StallWatch.Shared.Section("Board.Spread")) root.ApplyAll();
            }
        }
        finally
        {
            var more = root._spreadMore;
            root._spreadLeft = -1;
            root._spreadMore = false;
            if (more && !root._disposed) root.ApplyAll();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        PassDone(int.MaxValue);
        StopWaits();
        _watch?.Dispose(); _watchBoards?.Dispose(); _watchArchived?.Dispose();
        foreach (var r in Rows.Where(r => r != this)) r.Dispose();
        _allRow?.Dispose();
        Editor?.Dispose();
    }
}

public enum ChipMode { Off, Any, All }

public partial class LabelChip(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAny), nameof(IsAll), nameof(Shown))] public partial ChipMode Mode { get; set; }
    public bool IsAny => Mode == ChipMode.Any;
    public bool IsAll => Mode == ChipMode.All;
    public bool IsOn => Mode != ChipMode.Off;
    public string Shown => Mode == ChipMode.All ? "+" + Name : Name;
    public event Action? Changed;
    partial void OnModeChanged(ChipMode value) => Changed?.Invoke();

    ChipMode _before;
    bool _swallow;

    public void PressStarts() => _before = Mode;

    [RelayCommand]
    void Click()
    {
        if (_swallow) { _swallow = false; return; }
        Mode = Mode == ChipMode.Off ? ChipMode.Any : ChipMode.Off;
    }

    public void DoubleClick()
    {
        _swallow = true;
        Mode = _before == ChipMode.All ? ChipMode.Off : ChipMode.All;
    }

    public static (HashSet<string> Any, HashSet<string> All) Picked(IEnumerable<LabelChip> chips) => (
        chips.Where(c => c.IsAny).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
        chips.Where(c => c.IsAll).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
}

public sealed partial class ListViewModel(BoardViewModel board, string id, string name, IEnumerable<CardViewModel> cards, int all,
    bool minimized = false) : ObservableObject
{
    public BoardViewModel Board { get; } = board;
    public string Id { get; } = id;
    public string Key => $"{Board.KeyName}/{Id}";
    public string Name { get; } = name;
    public ObservableCollection<CardViewModel> Cards { get; } = new(cards);
    int all = all;

    public void Show(IReadOnlyList<CardViewModel> cards, int count)
    {
        all = count;
        ListSync.Sync(Cards, Board.SpreadCut(Cards, cards));
        Error = "";
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(HasCards));
        OnPropertyChanged(nameof(All));
        OnPropertyChanged(nameof(RemoveQuestion));
        PickedChanged();
    }

    public ColumnSort Sort => Board.SortOf(Key);
    public string SortText => Sort.IsManual ? "Manual" : ColumnSort.Label(Sort.By) + (Sort.Reversed ? ", reversed" : "");
    public string ManualText => Mark(Sort.IsManual, "Manual");
    public string TitleSortText => Mark(Sort.By == SortBy.Title, "A-Z");
    public string NewestSortText => Mark(Sort.By == SortBy.Newest, "Newest");
    public string LongestSortText => Mark(Sort.By == SortBy.Longest, "Longest in column");
    public string ReverseText => Mark(Sort.Reversed && !Sort.IsManual, "Reverse order");
    public bool IsSorted => !Sort.IsManual;
    static string Mark(bool on, string text) => on ? "✓ " + text : text;
    public void SortChanged()
    {
        foreach (var n in new[] { nameof(Sort), nameof(SortText), nameof(ManualText), nameof(TitleSortText), nameof(NewestSortText),
                     nameof(LongestSortText), nameof(ReverseText), nameof(IsSorted) }) OnPropertyChanged(n);
    }
    [RelayCommand] void SortManual() => Board.SetSort(this, ColumnSort.Manual);
    [RelayCommand] void SortTitle() => Board.SetSort(this, new(SortBy.Title, Sort.By == SortBy.Title && Sort.Reversed));
    [RelayCommand] void SortNewest() => Board.SetSort(this, new(SortBy.Newest, Sort.By == SortBy.Newest && Sort.Reversed));
    [RelayCommand] void SortLongest() => Board.SetSort(this, new(SortBy.Longest, Sort.By == SortBy.Longest && Sort.Reversed));
    [RelayCommand] void SortByNumber() => Board.OrderByNumber(this);
    [RelayCommand] void ReverseSort() { if (!Sort.IsManual) Board.SetSort(this, Sort with { Reversed = !Sort.Reversed }); }

    public string Count => Cards.Count == all ? $"{all}" : $"{Cards.Count} / {all}";
    public bool HasCards => Cards.Count > 0;

    public ObservableCollection<GhostTile> Ghosts { get; } = [];
    public bool HasGhosts => Ghosts.Count > 0;
    public void ShowGhosts(IEnumerable<CardViewModel> tiles)
    {
        var want = tiles.Distinct().Select(t => Ghosts.FirstOrDefault(g => ReferenceEquals(g.Tile, t)) ?? new GhostTile(t)).ToList();
        ListSync.Sync(Ghosts, want);
        OnPropertyChanged(nameof(HasGhosts));
    }
    public bool AllPicked => Cards.Count > 0 && Cards.All(c => c.IsPicked);
    public string PickText => AllPicked ? "Unpick" : "Pick all";
    [RelayCommand] void Pick() => Board.PickList(this);
    public void PickedChanged() { OnPropertyChanged(nameof(AllPicked)); OnPropertyChanged(nameof(PickText)); }

    BulkStart.Kind BulkKind => Board.BulkKindOf(Id);
    int BulkCount => Board.BulkCount(Id);
    public bool HasBulk => BulkKind != BulkStart.Kind.None;
    public string BulkText => BulkStart.Label(BulkKind, BulkCount, Board.BulkBlockedCount(Id), Board.BulkBusyCount(Id));
    public string BulkTip => BulkKind == BulkStart.Kind.Improve
        ? "Start an improve agent on every thin card (under 3 stars) showing in the backlog with no agent on it: each fills its description out (what's wanted, where, done when). The work itself isn't done. More than " + BulkStart.AskAbove + " asks first."
        : BulkKind == BulkStart.Kind.Qa
        ? "Run QA on every card showing in this column with no QA agent on it, an agent each. A card whose agent is still working, or waiting on a background task, is left out (Run QA on it to start it anyway). More than " + BulkStart.AskAbove + " asks first."
        : "Start an agent on every card showing in In Progress and a To Do (In Progress's button takes the backlog's too) with none on it, all at once; each is told which others run beside it, " +
          "and cards move to In Progress. A card blocked by one not yet in QA or done is left out (Work on it to start it anyway). " +
          "More than " + BulkStart.AskAbove + " asks first.";
    bool CanBulk() => BulkCount > 0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowBulk))] public partial bool ConfirmingBulk { get; set; }
    public bool ShowBulk => HasBulk && !ConfirmingBulk;
    public string BulkQuestion => BulkStart.Question(BulkKind, BulkCount);
    [RelayCommand(CanExecute = nameof(CanBulk))]
    void Bulk()
    {
        if (BulkStart.NeedsAsking(BulkCount)) ConfirmingBulk = true;
        else _ = Board.StartBulk(Id);
    }
    [RelayCommand] void ConfirmBulk() { ConfirmingBulk = false; _ = Board.StartBulk(Id); }
    [RelayCommand] void CancelBulk() => ConfirmingBulk = false;
    public void BulkChanged()
    {
        OnPropertyChanged(nameof(HasBulk)); OnPropertyChanged(nameof(ShowBulk)); OnPropertyChanged(nameof(BulkText)); OnPropertyChanged(nameof(BulkQuestion));
        BulkCommand.NotifyCanExecuteChanged();
    }

    public int All => all;
    public bool IsColumn => !Board.IsAll && Id is not (Core.Boards.Board.Backlog or Core.Boards.Board.Completed or Core.Boards.Board.Unsorted);
    public bool CanMinimize => !Board.IsAll;

    public string Kind { get; set; } = "";
    public ObservableCollection<StateGroup> Groups { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Unsplit))] [NotifyPropertyChangedFor(nameof(CardsDown))] [NotifyPropertyChangedFor(nameof(CardsAcross))] public partial bool IsSplit { get; set; }
    public bool Unsplit => !IsSplit;
    public bool CardsDown => Unsplit && !Board.Portrait;
    public bool CardsAcross => Unsplit && Board.Portrait;
    public double Width => Board.Portrait ? double.NaN : IsSplit ? Math.Max(240, Math.Max(1, Groups.Count) * (StateGroup.Width + 6) + 8) : Board.WidthOf(Key);
    public bool IsPortrait => Board.Portrait;
    public bool IsWide => !Board.Portrait;
    public void PortraitChanged() { OnPropertyChanged(nameof(IsPortrait)); OnPropertyChanged(nameof(IsWide)); OnPropertyChanged(nameof(CardsDown)); OnPropertyChanged(nameof(CardsAcross)); OnPropertyChanged(nameof(CanResize)); OnPropertyChanged(nameof(Width)); }
    public bool CanResize => !IsSplit && !Board.Portrait;
    public void Resize(double width, bool save) => Board.SetWidth(this, width, save);
    [RelayCommand] void ResetWidth() => Board.SetWidth(this, null, save: true);
    public void WidthChanged() { if (!double.IsNaN(Width) && Width != _shownWidth) { _shownWidth = Width; OnPropertyChanged(nameof(Width)); } }

    public void Regroup()
    {
        if (!Board.SplitByState || !CardStates.Splits(Kind))
        {
            if (Groups.Count > 0) Groups.Clear();
            IsSplit = false;
        }
        else
        {
            var want = CardStates.Group(Cards, c => c.State).Select(g =>
            {
                var group = Groups.FirstOrDefault(x => x.State == g.State) ?? new StateGroup(this, g.State);
                group.Show(g.Items);
                return group;
            }).ToList();
            ListSync.Sync(Groups, want);
            IsSplit = true;
        }
        WidthChanged();
        OnPropertyChanged(nameof(CanResize));
    }
    double _shownWidth = ColumnWidths.Default;
    public bool IsDoneColumn => IsColumn && Board.Columns.LastOrDefault()?.Id == Id;
    [RelayCommand] void WrapUp() => Board.WrapUp();
    public bool IsMinimized { get; } = minimized;
    public bool IsOpen => !IsMinimized;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHeaderPlain))] public partial bool IsRenaming { get; set; }
    [ObservableProperty] public partial string EditName { get; set; } = name;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHeaderPlain))] public partial bool ConfirmingRemove { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    public bool IsHeaderPlain => !IsRenaming && !ConfirmingRemove;
    public string RemoveQuestion => all == 0 ? $"Remove {Name}?" : $"Remove {Name}? Its {(all == 1 ? "card goes" : $"{all} cards go")} to the backlog.";

    [RelayCommand] void ToggleMinimized() => Board.SetMinimized(this, !IsMinimized);
    [RelayCommand] void StartRename() { if (!IsColumn) return; EditName = Name; Error = ""; IsRenaming = true; Board.Hold(this); }
    [RelayCommand] void CommitRename() => Board.Rename(this, EditName);
    [RelayCommand] void CancelRename() { IsRenaming = false; Error = ""; Board.Release(); }
    [RelayCommand] void AskRemove() { if (!IsColumn) return; Error = ""; ConfirmingRemove = true; Board.Hold(this); }
    [RelayCommand] void Remove() => Board.RemoveColumn(this);
    [RelayCommand] void KeepIt() { ConfirmingRemove = false; Error = ""; Board.Release(); }
}

public sealed partial class CardViewModel : ObservableObject
{
    [ObservableProperty] public partial bool IsPicked { get; set; }
    public Card Card { get; }
    public BoardViewModel Board { get; }
    public string Id => Card.Id;
    public string Title => Card.Title;
    public string Priority => Card.Priority;
    public bool HasPriority => Card.Priority.Length > 0;
    public string Kind => Card.Kind;
    public bool IsBug => Card.IsBug;
    public bool ShowsKind => !Card.Kind.Equals(CardTypes.Task, StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> Labels => Card.Labels;
    public string Description => Card.Description;
    TicketScore? _quality; bool _qualityInbox;
    public TicketScore Quality
    {
        get
        {
            var inbox = Board.OnInbox;
            if (_quality is null || _qualityInbox != inbox) { _quality = TicketQuality.Score(Card, inbox); _qualityInbox = inbox; }
            return _quality;
        }
    }
    public IReadOnlyList<MoveTarget> MoveTargets => Menu();
    readonly IReadOnlyList<(string Id, string Name)> _lists;
    public bool InQa { get; }
    public AgentViewModel? Agent { get; }
    public bool HasAgent => Agent is not null;
    public bool InDone { get; }
    public bool CanStart => !HasAgent && !InDone;
    public bool ShowImprove => CanStart && Card.Quality.Stars < TicketScore.Max;
    public CardState State => CardStates.Of(Agent?.Working == true, Agent?.NeedsYou == true, Agent?.IsFailed == true,
        Board.QaRunning?.Invoke(Id) == true, Board.InAttention(Card), HasBlockers, Agent?.IsPending == true);
    public string BoardName => Board.SelectedBoard ?? "";
    [ObservableProperty] public partial bool ShowsBoard { get; set; }
    public IRelayCommand WorkOnCommand { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AskingBlocked))] public partial string? BlockedAsk { get; set; }
    public bool AskingBlocked => BlockedAsk is not null;
    public IRelayCommand StartAnywayCommand { get; }
    public IRelayCommand CancelBlockedCommand { get; }
    public IRelayCommand OpenAgentCommand { get; }
    public IRelayCommand ImproveCommand { get; }
    public IRelayCommand RunQaCommand { get; }

    public bool QaWasRunning { get; }
    public bool ShowRunQa { get; }
    public bool QaOffered { get; }
    public IReadOnlyList<BlockerState> BlockerChips { get; }
    public bool HasBlockers => BlockerChips.Count > 0;
    public string BlockersKey { get; }
    public IReadOnlyList<SameIdChip> SameIdChips { get; init; } = [];
    public bool HasSameId => SameIdChips.Count > 0;
    public string SameIdKey => KeyOf(SameIdChips);
    public static string KeyOf(IReadOnlyList<SameIdChip> chips) => string.Join(" | ", chips.Select(c => c.Tip));
    public static string KeyOf(IReadOnlyList<BlockerState> blockers) =>
        string.Join(",", blockers.Select(b => $"{b.Id}:{b.Found}:{b.Cleared}:{b.Cycle}:{b.Card?.Card.Title}:{b.Card?.Column}:{b.Reason}:{b.Until}"));

    public CardViewModel(Card card, IEnumerable<(string Id, string Name)> lists, BoardViewModel board, AgentViewModel? agent = null,
        IReadOnlyList<BlockerState>? blockers = null)
    {
        BlockerChips = blockers ?? [];
        BlockersKey = KeyOf(BlockerChips);
        Card = card;
        Board = board;
        Agent = agent;
        QaWasRunning = board.QaRunning?.Invoke(card.Id) == true;
        WorkOnCommand = new AsyncRelayCommand(() => board.StartWork(this));
        StartAnywayCommand = new AsyncRelayCommand(() => board.StartWork(this, force: true));
        CancelBlockedCommand = new RelayCommand(() => board.CancelBlocked(this));
        OpenAgentCommand = new RelayCommand(() => { if (Agent is not null) board.OpenAgent?.Invoke(Agent); });
        ImproveCommand = new RelayCommand(() => board.StartImprove(this));
        RunQaCommand = new RelayCommand(() => board.StartQa(this));
        InDone = board.IsDone(card.Id);
        var inQa = board.InQa(card);
        QaOffered = inQa && !QaWasRunning && !InDone;
        ShowRunQa = QaOffered && board.OtherThanQaOn(card.Id) is null;
        InQa = inQa;
        _lists = lists.ToList();
        _ = QueueKey;
    }
}

public sealed record MoveTarget(string Label, IRelayCommand? Command, IReadOnlyList<MoveTarget>? Items = null);

public sealed record DecisionChoice(DecisionOption Option, IRelayCommand Command)
{
    public string Label => Option.Label;
    public string Description => Option.Description;
    public bool HasDescription => Option.Description.Length > 0;
    public bool Recommended => Option.Recommended;
    public string ActionText => Option.ActionText;
}

public sealed class CardAsk(AgentViewModel agent, TranscriptItem item, BoardViewModel board)
{
    public AgentViewModel Agent { get; } = agent;
    public TranscriptItem Item { get; } = item;
    public string Header => (Item is PermissionItem ? "Its agent asks to go on" : "Its agent asks") + " · open its chat";
    public IRelayCommand OpenAgentCommand { get; } = new RelayCommand(() => { board.Root.Editor = null; board.OpenAgent?.Invoke(agent); });
}

public sealed record DecisionPicture(Avalonia.Media.Imaging.Bitmap Picture, string File);

public sealed partial class BoardTab(BoardViewModel board, string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] public partial bool IsShown { get; set; }
    [ObservableProperty] public partial bool IsDefault { get; set; }
    [ObservableProperty] public partial bool NeedsYou { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNew), nameof(NewTip))] public partial int NewCount { get; set; }
    public bool HasNew => NewCount > 0;
    public string NewTip => NewCount == 1 ? "1 card new in For Human Attention" : $"{NewCount} cards new in For Human Attention";
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Pick() { var ctrl = board.TabCtrl; board.TabCtrl = false; board.PickBoard(Name, ctrl); }
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void SetDefault() => board.SetDefaultBoard(Name);
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanArchive), nameof(ArchiveText))] public partial int OpenCards { get; set; } = -1;
    public bool CanArchive => OpenCards == 0;
    public string ArchiveText => OpenCards switch
    {
        0 => "Archive board",
        < 0 => "Archive board (reading it…)",
        1 => "Archive board (1 card not done)",
        var n => $"Archive board ({n} cards not done)",
    };
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Archive() => board.ArchiveBoard(Name);
}

public partial class BoardMaker(BoardViewModel board, IEnumerable<string> columns) : ObservableObject
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Columns { get; set; } = string.Join(", ", columns);
    [ObservableProperty] public partial string Hint { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";

    [RelayCommand]
    void Create()
    {
        try { board.CreateBoard(Name, Columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)); }
        catch (Exception e) { Error = e.Message; return; }
        board.Root.Maker = null;
    }

    [RelayCommand] void Sort() => board.SortIntoBoards(Hint.Trim());
    [RelayCommand] void Cancel() => board.Root.Maker = null;
}

public partial class CardEditor : ObservableObject, IDisposable
{
    public void Dispose()
    {
        _enlargedOwned?.Dispose();
        _enlargedOwned = null;
    }

    public static readonly IReadOnlyList<string> Priorities = ["", "Highest", "High", "Medium", "Low", "Lowest"];
    readonly BoardViewModel _board;
    readonly CardViewModel? _card;
    public bool IsNew => _card is null;
    public string Heading => _card is null ? "New card" : _card.Id;
    public string Status => _card?.Card.Status is { Length: > 0 } s ? s : "Backlog";
    public IReadOnlyList<string> PriorityChoices => Priorities;
    public IReadOnlyList<string> TypeChoices { get; }
    [ObservableProperty] public partial string Type { get; set; }
    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Pictures), nameof(Quality), nameof(ShowImprove))] public partial string Description { get; set; }
    readonly ScoreMemo _qualityMemo = new();
    public TicketScore Quality => _qualityMemo.Of(TicketQuality.TicketText(Description ?? "", _card?.Card.Sections ?? ""), _card?.Card.Labels ?? [], _card is not null && _board.OnInbox);
    TicketScore ImproveQuality => TicketQuality.Score(TicketQuality.TicketText(Description ?? "", _card?.Card.Sections ?? ""), _card?.Card.Labels ?? []);
    public IReadOnlyList<Avalonia.Media.Imaging.Bitmap> Pictures => _board.Folder is null ? [] :
        Darg.Core.Platform.Pictures.InDescription(_board.Folder, Description, _board.FileStore).Select(p =>
        {
            try { using var f = new MemoryStream(_board.FileStore.ReadAllBytes(p)); return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(f, 720); }
            catch (Exception) { return null; }
        }).OfType<Avalonia.Media.Imaging.Bitmap>().ToList();
    public bool HasPictures => Pictures.Count > 0;
    partial void OnDescriptionChanged(string value) => OnPropertyChanged(nameof(HasPictures));

    public void AddPicture(string path)
    {
        if (_board.Folder is null) return;
        try
        {
            var rel = Darg.Core.Platform.Pictures.Add(_board.Folder, path, _board.FileStore);
            Description = (Description.TrimEnd() + $"\n\n![]({rel})").TrimStart();
            Error = "";
        }
        catch (Exception e) { Error = e.Message; }
    }
    [ObservableProperty] public partial string LabelsText { get; set; }
    [ObservableProperty] public partial string Priority { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    public string? CardId => _card?.Id;
    public string? FilePath => _card is null || _board.Folder is null ? null : Path.Combine(_board.Folder, "items", _card.Card.File).Replace('\\', '/');
    bool HasAgent => _card is not null && (_board.AgentFor?.Invoke(_card.Id) is not null);
    public bool CanWorkOn => _card is not null && !HasAgent && !_card.InDone;
    public bool ShowImprove => CanWorkOn && ImproveQuality.Stars < TicketScore.Max;
    public bool InQa => _card is not null && _board.InQa(_card.Card);
    public bool InAttention => _card is not null && _board.InAttention(_card.Card);
    public bool CanRunQa => InQa && _card is not null && !_card.InDone && _board.QaRefusal(_card.Id) is null;
    [RelayCommand]
    void RunQa()
    {
        if (_card is null) return;
        if (_board.QaRefusal(_card.Id) is { } why) { Error = why; OnPropertyChanged(nameof(CanRunQa)); return; }
        _board.Root.Editor = null;
        _board.StartQa(_card);
    }
    public bool CanSendBack => (InQa || InAttention) && CanWorkOn && !ShowDecision;
    public bool HasReport => _card is not null && _board.ReportFor?.Invoke(_card.Id) is not null;
    [RelayCommand]
    void OpenReport() { if (_card is not null && _board.ReportFor?.Invoke(_card.Id) is { } f) { _board.Root.Editor = null; _board.OpenReport?.Invoke(f); } }
    public string WorkOnText => InQa ? "▶ Get it running to try" : "▶ Work on this";
    [ObservableProperty] public partial string SendBackNotes { get; set; } = "";
    [ObservableProperty] public partial string AttentionWhy { get; set; } = "";
    public IReadOnlyList<MoveTarget> FlowTargets { get; private set; } = [];

    public CardDecision? Decision { get; }
    public bool ShowDecision => Decision is not null && InAttention;

    public IReadOnlyList<CardAsk> AgentAsks { get; private set; } = [];
    public bool ShowAgentAsks => AgentAsks.Count > 0 && !ShowDecision;

    void RefreshAgentAsks()
    {
        var asks = _card is null ? [] : (_board.CardAgents?.Invoke(_card.Id) ?? [])
            .SelectMany(a => a.PendingAsks.Select(i => new CardAsk(a, i, _board))).ToList();
        if (asks.Select(a => a.Item).SequenceEqual(AgentAsks.Select(a => a.Item))) return;
        AgentAsks = asks;
        OnPropertyChanged(nameof(AgentAsks)); OnPropertyChanged(nameof(ShowAgentAsks));
    }

    public (string When, string Text)? SendBackReason { get; private set; }
    public bool ShowSendBack => SendBackReason is not null;
    public string SendBackWhen => SendBackReason?.When is { Length: > 0 } w ? "Sent back " + w : "Sent back";
    const int FoldLines = 8, FoldChars = 700;
    public string SendBackText
    {
        get
        {
            var full = SendBackReason?.Text ?? "";
            var lines = full.Split('\n');
            if (lines.Length <= FoldLines && full.Length <= FoldChars) return full;
            var cut = string.Join("\n", lines.Take(FoldLines));
            return (cut.Length > FoldChars ? cut[..FoldChars] : cut).TrimEnd() + " …";
        }
    }
    public string QaNotesFull { get; private set; } = "";

    public void RefreshSendBack()
    {
        (string When, string Text)? reason = null;
        var full = "";
        if (_card is not null && _board.Folder is { } rf)
        {
            string raw;
            try { raw = _board.FileStore.ReadAllText(Path.GetFullPath(Path.Combine(rf, "items", _card.Card.File))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            if (_board.InRework(BoardStore.Parse(raw, _card.Card.File) ?? _card.Card))
            {
                reason = QaNotes.Latest(raw);
                full = CardIndex.QaNotesOf(raw);
            }
        }
        if (reason == SendBackReason && full == QaNotesFull) return;
        SendBackReason = reason; QaNotesFull = full;
        OnPropertyChanged(nameof(SendBackReason)); OnPropertyChanged(nameof(ShowSendBack)); OnPropertyChanged(nameof(SendBackWhen));
        OnPropertyChanged(nameof(SendBackText)); OnPropertyChanged(nameof(QaNotesFull));
    }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SendBackFullLabel))] public partial bool SendBackFullOpen { get; set; }
    public string SendBackFullLabel => SendBackFullOpen ? "Hide QA notes" : "Full QA notes";
    [RelayCommand] void ToggleFullQaNotes() => SendBackFullOpen = !SendBackFullOpen;
    public bool MissingDecision => _card is not null && Decision is null && InAttention;
    public string DecisionQuestion => Decision?.Question ?? "";
    public string DecisionContext => Decision?.Context ?? "";
    public bool HasDecisionContext => DecisionContext.Length > 0;
    public IReadOnlyList<DecisionPicture> DecisionPictures { get; } = [];
    public bool HasDecisionPictures => DecisionPictures.Count > 0;
    public Avalonia.Media.Imaging.Bitmap? Enlarged => _enlargedOwned ?? _enlargedBox;
    Avalonia.Media.Imaging.Bitmap? _enlargedBox;
    Avalonia.Media.Imaging.Bitmap? _enlargedOwned;
    void SetEnlarged(Avalonia.Media.Imaging.Bitmap? box, string? file)
    {
        Avalonia.Media.Imaging.Bitmap? read = null;
        if (file is not null)
            try { using var f = new MemoryStream(_board.FileStore.ReadAllBytes(file)); read = new Avalonia.Media.Imaging.Bitmap(f); }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"BoardViewModel: {swallowed.Message}"); }
        _enlargedOwned?.Dispose();
        _enlargedOwned = read;
        _enlargedBox = box;
        OnPropertyChanged(nameof(Enlarged)); OnPropertyChanged(nameof(IsEnlarged)); OnPropertyChanged(nameof(EnlargedCaption));
    }
    public bool IsEnlarged => Enlarged is not null;
    int _enlargedAt = -1;
    public string EnlargedCaption => !IsEnlarged ? "" : (DecisionPictures.Count > 1 ? $"{_enlargedAt + 1} of {DecisionPictures.Count} · ← → for the others · " : "")
        + "click or Esc to close";
    [RelayCommand] void Enlarge(DecisionPicture? picture)
    {
        var at = picture is null ? -1 : DecisionPictures.ToList().IndexOf(picture);
        if (at >= 0) ShowEnlarged(at);
    }
    [RelayCommand] void CloseEnlarged() { SetEnlarged(null, null); _enlargedAt = -1; }
    public void StepEnlarged(int by)
    {
        if (!IsEnlarged || DecisionPictures.Count < 2) return;
        ShowEnlarged(((_enlargedAt + by) % DecisionPictures.Count + DecisionPictures.Count) % DecisionPictures.Count);
    }
    void ShowEnlarged(int at)
    {
        var picture = DecisionPictures[at];
        _enlargedAt = at;
        SetEnlarged(picture.Picture, picture.File);
    }
    public string DecisionAskedBy => Decision is null ? "" : Decision.Drafted ? "Drafted by Darg from the card: check it fits."
        : Decision.AskedBy.Length > 0 ? "Asked by " + Decision.AskedBy : "";
    public IReadOnlyList<DecisionChoice> DecisionChoices { get; } = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AnswerOwnCommand))] public partial string DecisionNotes { get; set; } = "";
    public string WhyHere { get; } = "";
    public bool HasWhyHere => WhyHere.Length > 0;
    [ObservableProperty] public partial bool DescriptionOpen { get; set; } = true;
    [RelayCommand] void OpenDescription() => DescriptionOpen = true;

    void Answer(string answer)
    {
        if (_card is null) return;
        if (_board.Decide(_card.Id, answer, DecisionNotes) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }
    bool CanAnswerOwn => DecisionNotes.Trim().Length > 0;
    [RelayCommand(CanExecute = nameof(CanAnswerOwn))]
    void AnswerOwn()
    {
        var own = DecisionNotes.Trim();
        DecisionNotes = "";
        Answer(own);
    }

    public CardEditor(BoardViewModel board, CardViewModel? card)
    {
        _board = board; _card = card;
        RefreshSendBack();
        if (card is not null && board.InAttention(card.Card) && board.Folder is { } folder)
        {
            string text;
            try { text = _board.FileStore.ReadAllText(Path.GetFullPath(Path.Combine(folder, "items", card.Card.File))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = ""; }
            Decision = CardDecision.Read(text) is { Valid: true } d ? d : null;
            WhyHere = CardDecision.WhyHere(text);
            if (Decision is not null)
                DecisionPictures = Darg.Core.Platform.Pictures.InDescription(Path.Combine(folder, "items"), text, _board.FileStore).Select(p =>
                {
                    try { using var f = new MemoryStream(_board.FileStore.ReadAllBytes(p)); return new DecisionPicture(Avalonia.Media.Imaging.Bitmap.DecodeToWidth(f, 720), p); }
                    catch (Exception) { return null; }
                }).OfType<DecisionPicture>().ToList();
            DecisionChoices = (Decision?.Options ?? []).OrderByDescending(o => o.Recommended)
                .Select(o => new DecisionChoice(o, new RelayCommand(() => Answer(o.Label)))).ToList();
            DescriptionOpen = Decision is null;
        }
        Title = card?.Title ?? "";
        Description = card?.Description ?? "";
        LabelsText = card is null ? "" : string.Join(", ", card.Labels);
        Priority = card?.Priority ?? "";
        Type = CardTypes.All.FirstOrDefault(t => t.Equals(card?.Card.Kind, StringComparison.OrdinalIgnoreCase)) ?? card?.Card.Kind ?? CardTypes.Task;
        TypeChoices = CardTypes.All.Contains(Type) ? CardTypes.All : [.. CardTypes.All, Type];
        FlowTargets = MakeFlowTargets();
        InitBlockers();
        InitSameId();
        InitStory();
        RefreshAgentAsks();
        _typedSaved = Typed();
    }

    string _typedSaved;

    string Typed() => string.Join("\u0001", Title, Description, LabelsText, Priority, Type, BlockedByText);

    public bool SaveTyped(string under)
    {
        if (_card is null || _board.Folder is not { } folder || Title.Trim().Length == 0 || BlockersError(_card.Id) is not null) return false;
        if (!AutoSync.Inside(folder, under)) return false;
        var typed = Typed();
        if (typed == _typedSaved) return false;
        BoardStore.Update(_board.FileStore, folder, _card.Id, Title, Description, LabelList(), Priority,
            _card.Card.Type.Length == 0 && Type == CardTypes.Task ? null : Type);
        SaveBlockers(folder, _card.Id, _card.Card.BlockedBy);
        _typedSaved = typed;
        return true;
    }

    List<MoveTarget> MakeFlowTargets() => _card is not { } card || HasAgent || card.InDone ? [] : _board.FlowList().Select(f => new MoveTarget("▶ " + f.Name, new RelayCommand(() =>
    {
        _board.Root.Editor = null;
        _board.StartFlow(card, f);
    }))).ToList();

    public void AgentChanged()
    {
        RefreshAgentAsks();
        FlowTargets = MakeFlowTargets();
        OnPropertyChanged(nameof(FlowTargets));
        OnPropertyChanged(nameof(CanWorkOn));
        OnPropertyChanged(nameof(ShowImprove));
        OnPropertyChanged(nameof(CanSendBack)); OnPropertyChanged(nameof(CanRunQa)); OnPropertyChanged(nameof(CanQaVerdict)); OnPropertyChanged(nameof(CanToAttention)); OnPropertyChanged(nameof(HasReport)); OnPropertyChanged(nameof(InAttention));
    }

    IEnumerable<string> LabelList() => LabelsText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    bool _saving;

    [RelayCommand]
    async Task Save()
    {
        if (_board.Folder is null || _saving) return;
        if (Title.Trim().Length == 0) { Error = "A card needs a title."; return; }
        if (BlockersError(_card?.Id) is { } blockError) { Error = blockError; return; }
        try
        {
            if (_card is null)
            {
                _saving = true;
                Card made;
                try { made = await _board.CardMaking.Create(_board.Folder, Title, Description, LabelList(), Priority, Type); }
                finally { _saving = false; }
                SaveBlockers(_board.Folder, made.Id, []);
                _board.PlaceLater(_board.Folder, made.Id);
            }
            else
            {
                BoardStore.Update(_board.FileStore, _board.Folder, _card.Id, Title, Description, LabelList(), Priority,
                    _card.Card.Type.Length == 0 && Type == CardTypes.Task ? null : Type);
                SaveBlockers(_board.Folder, _card.Id, _card.Card.BlockedBy);
            }
        }
        catch (Exception e) { Error = e.Message; return; }
        _board.Root.Editor = null;
        _board.Reload();
    }

    [RelayCommand] void Cancel() => _board.Root.Editor = null;

    public bool CanDone => _card is not null;
    [ObservableProperty] public partial bool ConfirmingDelete { get; set; }
    public string DeleteLabel => ConfirmingDelete ? "Click again to delete" : "Delete";
    partial void OnConfirmingDeleteChanged(bool value) => OnPropertyChanged(nameof(DeleteLabel));

    [RelayCommand]
    void Done()
    {
        if (_card is null) return;
        _board.Root.Editor = null;
        _board.MarkDone(_card);
    }

    [RelayCommand]
    void Delete()
    {
        if (_card is null || _board.Folder is null) return;
        if (!ConfirmingDelete) { ConfirmingDelete = true; return; }
        try { BoardStore.Delete(_board.FileStore, _board.Folder, _card.Id); }
        catch (Exception e) { Error = e.Message; return; }
        _board.Root.Editor = null;
        _board.Reload();
        _board.Status = $"Deleted {_card.Id} (it's in the board's .deleted folder)";
    }

    [RelayCommand]
    async Task WorkOn()
    {
        if (_card is null) return;
        if (_board.WorkRefusal(_card.Id) is { } busy) { Error = busy; OnPropertyChanged(nameof(CanWorkOn)); return; }
        if (!InQa && await _board.OpenBlockersFresh(_card.Card) is { Count: > 0 } open) { BlockedAsk = BlockedStart.Question(open); return; }
        if (_card is null || _board.Root.Editor != this) return;
        if (_board.WorkRefusal(_card.Id) is { } since) { Error = since; OnPropertyChanged(nameof(CanWorkOn)); return; }
        _board.Root.Editor = null;
        _ = _board.StartWork(_card, force: true);
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AskingBlocked))] public partial string? BlockedAsk { get; set; }
    public bool AskingBlocked => BlockedAsk is not null;
    [RelayCommand]
    void StartAnyway()
    {
        if (_card is null) return;
        BlockedAsk = null;
        _board.Root.Editor = null;
        _board.StartWork(_card, force: true);
    }
    [RelayCommand] void CancelBlocked() => BlockedAsk = null;

    public bool CanQaVerdict => (InQa || InAttention) && CanWorkOn && !ShowDecision;
    public bool CanToAttention => InQa && HasAttentionColumn;
    public bool HasAttentionColumn => _board.HasAttentionColumn;
    [RelayCommand]
    void QaToAttention()
    {
        if (_card is null) return;
        if (_board.MoveToAttention(_card.Id, AttentionWhy) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }
    [RelayCommand]
    void QaDone()
    {
        if (_card is null) return;
        var id = _card.Id;
        if (_board.Approve(id) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
        _board.Root.Approved?.Invoke(id);
    }

    [RelayCommand]
    void SendBack()
    {
        if (_card is null) return;
        if (_board.SendBack(_card, SendBackNotes) is { } error) { Error = error; return; }
        var failed = SendBackAlso.Select(c => c.Board.SendBack(c, SendBackNotes) is { } e ? $"{c.Id}: {e}" : null).OfType<string>().ToList();
        if (failed.Count > 0) { Error = "Sent back " + _card.Id + "; not " + string.Join("; ", failed); SendBackAlso = []; return; }
        _board.Root.Editor = null;
    }

    public IReadOnlyList<CardViewModel> SendBackAlso
    {
        get;
        set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(SendBackAlsoText)); }
    } = [];
    public string SendBackAlsoText => SendBackAlso.Count == 0 ? ""
        : $"Send back also sends {string.Join(", ", SendBackAlso.Select(c => c.Id))} back with these notes.";

    [RelayCommand]
    void Improve()
    {
        if (_card is null) return;
        _board.Root.Editor = null;
        _board.StartImprove(_card);
    }
}

public static class Bools
{
    public static readonly Avalonia.Data.Converters.FuncValueConverter<bool, string> CreateOrSave = new(isNew => isNew ? "Create" : "Save");
    public static readonly Avalonia.Data.Converters.FuncValueConverter<bool, string> ChangeOrAddPicture = new(has => has ? "Change picture…" : "Add picture…");
}
