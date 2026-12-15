using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>WOR-0214: the All board and the split by state.
///
/// The All board is every card of the project on one board, its lists every board's merged by name
/// (<see cref="CardStates.MergeColumns"/>). Picking it makes every board a row, as Ctrl+clicking each tab would, so
/// everything that works on the rows (moves, agents, picks, decisions, the reports written as cards move) works as it
/// always has; the view then draws one row, <see cref="AllRow"/>, whose lists hold those rows' own card tiles. Each card
/// keeps its board and its tile names it.
///
/// Split by state draws a list as narrow sub-columns, one per <see cref="CardState"/> its cards are in. Each board (and the
/// All board) keeps its own switch, in the instance's board-views file (<see cref="BoardViews"/>).</summary>
public partial class BoardViewModel
{
    BoardViews.View? _views;
    BoardViews.View Views => Root._views ??= BoardViews.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder);

    /// <summary>This is the All board's row: it reads no folder; its lists are made from the rows'.</summary>
    public bool IsAll { get; }
    /// <summary>The name a list's sort and split are kept under: the board's, or <see cref="BoardViews.AllKey"/>.</summary>
    public string? KeyName => IsAll ? BoardViews.AllKey : SelectedBoard;

    /// <summary>The All board is showing (the root's).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(QueuesHidden), nameof(ShowsQueueToggle))] public partial bool ShowingAll { get; set; }
    /// <summary>WOR-0463: the person hid the queue lanes strip while the All board shows, to see the board's own lists clearly.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(QueuesHidden), nameof(QueueToggleText))] public partial bool HideQueuesOnAll { get; set; }
    /// <summary>The strip is out of the way: hidden by the toggle, and only on the All board.</summary>
    public bool QueuesHidden => ShowingAll && HideQueuesOnAll;
    public bool ShowsQueueToggle => ShowingAll && Queues is not null;
    public string QueueToggleText => HideQueuesOnAll ? "Show queues" : "Hide queues";
    [RelayCommand] void ToggleQueues() => HideQueuesOnAll = !HideQueuesOnAll;
    BoardViewModel? _allRow;
    readonly ObservableCollection<BoardViewModel> _allRows = [];
    /// <summary>The All board's row, made the first time it's picked.</summary>
    public BoardViewModel? AllRow => _allRow;
    /// <summary>The rows the view draws: the boards' own, or the All board alone.</summary>
    public ObservableCollection<BoardViewModel> ShownRows => ShowingAll ? _allRows : Rows;
    /// <summary>Some board holds a card whose agent needs the person (WOR-0262): the All tab is lit.</summary>
    [ObservableProperty] public partial bool AnyNeedsYou { get; set; }
    /// <summary>The All tab is there once the project has two boards or more.</summary>
    public bool HasAllTab => _parent is null && Boards.Count > 1;

    /// <summary>The All board's row.</summary>
    BoardViewModel(BoardViewModel parent, bool all)
    {
        Ui = parent.Ui;
        FileStore = parent.FileStore;
        _project = parent._project;
        Services = parent.Services;
        _parent = parent;
        IsAll = all;
        SplitByState = Views.Split.Contains(BoardViews.AllKey);
    }

    /// <summary>The All tab: show every card of the project on one board.</summary>
    [RelayCommand]
    void PickAllBoard() => SetAll(true);

    /// <summary>The root has been made: a board picked from here on (not the first, while the All board is restored) leaves the All board.</summary>
    bool _made;

    /// <summary>The picked board changed other than by its tab (which leaves the All board first): leave it, so that board shows.</summary>
    void LeaveAll()
    {
        if (_parent is not null || !_made || !ShowingAll || _keepAll) return;
        ShowingAll = false;
        Views.All = false;
        BoardViews.Save(FileStore, _project.Id, Views, instanceFolder: Services.InstanceFolder);
        OnPropertyChanged(nameof(ShownRows));
        OnPropertyChanged(nameof(ActiveSplit));
    }

    void SetAll(bool on)
    {
        if (_parent is not null || ShowingAll == on) return;
        if (on && _allRow is null) { _allRow = new BoardViewModel(this, all: true); _allRows.Add(_allRow); }
        ShowingAll = on;
        Views.All = on;
        BoardViews.Save(FileStore, _project.Id, Views, instanceFolder: Services.InstanceFolder);
        OnPropertyChanged(nameof(ShownRows));
        OnPropertyChanged(nameof(ActiveSplit));
        _notice = null;
        SyncRows();
    }

    /// <summary>This board's columns are split by state, a narrow sub-column per state (kept per board).</summary>
    [ObservableProperty] public partial bool SplitByState { get; set; }

    partial void OnSplitByStateChanged(bool value)
    {
        if (KeyName is { } key && (value ? Views.Split.Add(key) : Views.Split.Remove(key))) BoardViews.Save(FileStore, _project.Id, Views, instanceFolder: Services.InstanceFolder);
        foreach (var l in Lists) l.Regroup();
        Root.OnPropertyChanged(nameof(ActiveSplit));
    }

    /// <summary>The section header's By state switch: the All board's while it shows, else the picked board's.</summary>
    public bool ActiveSplit
    {
        get => ShowingAll && _allRow is { } a ? a.SplitByState : SplitByState;
        set { if (ShowingAll && _allRow is { } a) a.SplitByState = value; else SplitByState = value; }
    }

    /// <summary>The section header carries the switch while one board shows (or the All board); with several rows, each
    /// row's header has its own.</summary>
    public bool ShowsSectionSplit => ShowingAll || Rows.Count == 1;

    /// <summary>The split view must be drawn again: agents' states changed (a turn started, a question asked). Held
    /// a moment so a burst of changes regroups once.</summary>
    public void StatesChanged()
    {
        var root = Root;
        if (!root.Rows.Any(r => r.SplitByState) && root._allRow?.SplitByState != true) return;
        if (root._regroupPosted) return;
        root._regroupPosted = true;
        Ui.Post(() =>
        {
            root._regroupPosted = false;
            foreach (var r in root.Rows.Append(root._allRow).OfType<BoardViewModel>().Where(r => r.SplitByState))
                foreach (var l in r.Lists) l.Regroup();
        }, UiPriority.Background);
    }
    bool _regroupPosted;

    /// <summary>The All board's lists made again from the rows' (after any row is drawn): a list per name, holding each
    /// row's cards of that name in board order, or in the All list's own sort.</summary>
    void BuildMerged()
    {
        var root = Root;
        if (!root.ShowingAll || root._allRow is not { } all) return;
        var rows = root.Rows.Where(r => r._board is not null).ToList();
        var names = CardStates.MergeColumns(rows.Select(r => (IReadOnlyList<string>)r.Lists.Select(l => l.Name).ToList()));
        var old = new Dictionary<string, ListViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in all.Lists) old.TryAdd(l.Name, l);
        var lists = new List<ListViewModel>();
        var shown = 0;
        foreach (var name in names)
        {
            var parts = rows.SelectMany(r => r.Lists.Where(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
            var views = parts.SelectMany(p => p.Cards).ToList();
            var byCard = new Dictionary<Card, CardViewModel>(ReferenceEqualityComparer.Instance);
            foreach (var v in views) byCard.TryAdd(v.Card, v);
            var sort = all.SortOf(BoardViews.AllKey + "/" + name);
            var cards = sort.IsManual ? views : sort.Apply(views.Select(v => v.Card)).Select(c => byCard[c]).ToList();
            shown += cards.Count;
            var count = parts.Sum(p => p.All);
            if (old.TryGetValue(name, out var list)) list.Show(cards, count);
            else list = new ListViewModel(all, name, name, cards, count);
            list.Kind = parts.Select(p => p.Kind).FirstOrDefault(k => k.Length > 0) ?? "";
            list.ShowGhosts(parts.SelectMany(p => p.Ghosts).Select(g => g.Tile)); // WOR-0282: every board's ghosts of that list
            lists.Add(list);
        }
        ListSync.Sync(all.Lists, lists);
        foreach (var l in all.Lists) { l.SortChanged(); l.Regroup(); }
        var total = rows.Sum(r => r._board!.AllCards.Count());
        root.CountText = $"{shown} of {total} cards on {rows.Count} boards";
        root.Status = root._notice ?? root.SameIdsText() ?? root.CountText;
    }

    /// <summary>Test hook: what picks a card's story board in place of Haiku (<see cref="StoryBoards.Place"/>'s suggest).</summary>
    public static Func<Card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)>, Task<string?>>? CategorySuggest { get; set; }

    /// <summary>Starting a card from the default board (WOR-0460): it is put on the board of its story first
    /// (<see cref="StoryBoards.Place"/>, the same strict pick a new card gets), then started where it now is. When no story
    /// is plain it stays on the default board and starts there, as it always did.</summary>
    async Task CategoriseThenStart(CardViewModel card, bool force)
    {
        var root = Root;
        var to = await PlaceFromInbox(card.Id);
        if (to is not null && root.Show(card.Id) is { } moved)
        {
            root._notice = $"Put {card.Id} on {to} before starting it";
            await moved.Board.StartWork(moved, force);
            return;
        }
        await StartWorkHere(card, force);
    }

    /// <summary>The board a card waiting on the default board moves to, null when no story is plain (WOR-0460's pick).</summary>
    async Task<string?> PlaceFromInbox(string id)
    {
        var root = Root;
        if (_project.Boards is { } boards && InboxName is { } inbox)
            return await StoryBoards.Place(FileStore, boards, inbox, id, a => root.AgentFor?.Invoke(a) is not null, CategorySuggest, ArchivedNow(), root.Launcher);
        return null;
    }

    /// <summary>A queue's next card (WOR-0477): when it is waiting on the default board, the task that puts it on its story
    /// board (the boards are read again once it has); null when there is nothing to do, so the queue starts it as it was.</summary>
    internal Task? PlaceQueued(string id)
    {
        var root = Root;
        if (root.Boards.Count < 2 || root.InboxName is not { } inbox || WorkRefusal(id) is not null) return null;
        if (root.FindQueued(id) is not { } found || !found.Board.Equals(inbox, StringComparison.OrdinalIgnoreCase)) return null;
        return PlaceThenRead(id);
    }

    async Task PlaceThenRead(string id)
    {
        var to = await PlaceFromInbox(id);
        if (to is null) return;
        Root._notice = $"Put {id} on {to} before starting it";
        Root.ReloadAll(); // the await came back on the UI thread
    }

    /// <summary>Work on N / Work All from the default board (WOR-0477): each of these cards that is waiting on this row's board
    /// goes to its story board first. Returns the ones that moved (with the board) and those left, which start here as before.</summary>
    async Task<(List<Card> Left, List<(string Id, string To)> Moved)> PlaceFree(List<Card> cards)
    {
        var moved = new List<(string Id, string To)>();
        if (!OnInbox || InboxName is null) return (cards, moved);
        foreach (var card in cards.Where(c => !InQa(c)))
            if (WorkRefusal(card.Id) is null && await PlaceFromInbox(card.Id) is { } to) moved.Add((card.Id, to));
        return (cards.Where(c => moved.All(m => m.Id != c.Id)).ToList(), moved);
    }

    /// <summary>Starts the cards <see cref="PlaceFree"/> moved, each on the board it went to (that board needn't be showing),
    /// as a queue's start does. Says what happened.</summary>
    string StartMoved(List<(string Id, string To)> moved)
    {
        if (moved.Count == 0) return "";
        var said = new List<string>();
        foreach (var (id, to) in moved)
            said.Add(StartQueued(id) is { } why ? $"Put {id} on {to}, but couldn't start it: {why}." : $"Put {id} on {to} and started it.");
        Root.ReloadAll();
        return string.Join(" ", said);
    }

    /// <summary>Cards dropped on an All list: each goes to the list of that name on its own board (a drop never moves a
    /// card between boards here). A card whose board has no such list stays, named.</summary>
    void DropMerged(IReadOnlyList<CardViewModel> cards, ListViewModel list, string? beforeId)
    {
        var root = Root;
        var stayed = new List<string>();
        var moved = 0;
        foreach (var group in cards.GroupBy(c => c.Board))
        {
            var row = group.Key;
            // ListOrder's items are tuples, so FirstOrDefault would never be null: look for the id
            if (row._board?.ListOrder().Where(l => l.Name.Equals(list.Name, StringComparison.OrdinalIgnoreCase)).Select(l => l.Id).FirstOrDefault() is not { } to)
            {
                stayed.AddRange(group.Select(c => $"{c.Id} ({row.SelectedBoard} has no {list.Name})"));
                continue;
            }
            var before = beforeId is not null && row._board.AllCards.Any(c => c.Id == beforeId) ? beforeId : null;
            row.Move(group.ToList(), to, before);
            moved += group.Count();
        }
        root._notice = stayed.Count == 0 ? null
            : $"Moved {moved} to {list.Name}; left {string.Join(", ", stayed)} where {(stayed.Count == 1 ? "it was" : "they were")}";
        BuildMerged();
    }
}

/// <summary>One state's cards in a split list (WOR-0214): a narrow sub-column with its heading and count. Cards
/// dropped on it go to its list (its Tag is the list's key).</summary>
public sealed partial class StateGroup(ListViewModel list, CardState state) : ObservableObject
{
    public const double Width = 214;
    public ListViewModel List { get; } = list;
    public CardState State { get; } = state;
    public string Key => List.Key;
    public string Name => CardStates.Label(State, List.Kind);
    public ObservableCollection<CardViewModel> Cards { get; } = [];
    public string Count => Cards.Count.ToString(CultureInfo.InvariantCulture);
    public bool IsBlocked => State == CardState.Blocked;
    public bool IsWorking => State is CardState.Working or CardState.RunningQa;
    public bool IsNeeds => State == CardState.NeedsYou;
    public bool IsFailed => State == CardState.Failed;

    public void Show(IReadOnlyList<CardViewModel> cards)
    {
        ListSync.Sync(Cards, cards);
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(Name));
    }
}
