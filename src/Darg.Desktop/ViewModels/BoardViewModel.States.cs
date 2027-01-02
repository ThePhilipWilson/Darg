using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    BoardViews.View? _views;
    BoardViews.View Views => Root._views ??= BoardViews.Load(FileStore, _project.Id, instanceFolder: Services.InstanceFolder);

    public bool IsAll { get; }
    public string? KeyName => IsAll ? BoardViews.AllKey : SelectedBoard;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(QueuesHidden), nameof(ShowsQueueToggle))] public partial bool ShowingAll { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(QueuesHidden), nameof(QueueToggleText))] public partial bool HideQueuesOnAll { get; set; }
    public bool QueuesHidden => ShowingAll && HideQueuesOnAll;
    public bool ShowsQueueToggle => ShowingAll && Queues is not null;
    public string QueueToggleText => HideQueuesOnAll ? "Show queues" : "Hide queues";
    [RelayCommand] void ToggleQueues() => HideQueuesOnAll = !HideQueuesOnAll;
    BoardViewModel? _allRow;
    readonly ObservableCollection<BoardViewModel> _allRows = [];
    public BoardViewModel? AllRow => _allRow;
    public ObservableCollection<BoardViewModel> ShownRows => ShowingAll ? _allRows : Rows;
    [ObservableProperty] public partial bool AnyNeedsYou { get; set; }
    public bool HasAllTab => _parent is null && Boards.Count > 1;

    BoardViewModel(BoardViewModel parent, bool all)
    {
        Ui = parent.Ui;
        FileStore = parent.FileStore;
        _project = parent._project;
        Services = parent.Services;
        CardMaking = null!;
        _parent = parent;
        IsAll = all;
        SplitByState = Views.Split.Contains(BoardViews.AllKey);
    }

    [RelayCommand]
    void PickAllBoard() => SetAll(true);

    bool _made;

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

    [ObservableProperty] public partial bool SplitByState { get; set; }

    partial void OnSplitByStateChanged(bool value)
    {
        if (KeyName is { } key && (value ? Views.Split.Add(key) : Views.Split.Remove(key))) BoardViews.Save(FileStore, _project.Id, Views, instanceFolder: Services.InstanceFolder);
        foreach (var l in Lists) l.Regroup();
        Root.OnPropertyChanged(nameof(ActiveSplit));
    }

    public bool ActiveSplit
    {
        get => ShowingAll && _allRow is { } a ? a.SplitByState : SplitByState;
        set { if (ShowingAll && _allRow is { } a) a.SplitByState = value; else SplitByState = value; }
    }

    public bool ShowsSectionSplit => ShowingAll || Rows.Count == 1;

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
            list.ShowGhosts(parts.SelectMany(p => p.Ghosts).Select(g => g.Tile));
            lists.Add(list);
        }
        ListSync.Sync(all.Lists, lists);
        foreach (var l in all.Lists) { l.SortChanged(); l.Regroup(); }
        var total = rows.Sum(r => r._board!.AllCards.Count());
        root.CountText = $"{shown} of {total} cards on {rows.Count} boards";
        root.Status = root._notice ?? root.SameIdsText() ?? root.CountText;
    }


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

    async Task<string?> PlaceFromInbox(string id)
    {
        var root = Root;
        if (_project.Boards is { } boards && InboxName is { } inbox)
            return await StoryBoards.Place(FileStore, boards, inbox, id, a => root.AgentFor?.Invoke(a) is not null, Services.StoryGuess is { } guess ? guess.Suggest : null, ArchivedNow(), root.Launcher);
        return null;
    }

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
        Root.ReloadAll();
    }

    async Task<(List<Card> Left, List<(string Id, string To)> Moved)> PlaceFree(List<Card> cards)
    {
        var moved = new List<(string Id, string To)>();
        if (!OnInbox || InboxName is null) return (cards, moved);
        foreach (var card in cards.Where(c => !InQa(c)))
            if (WorkRefusal(card.Id) is null && await PlaceFromInbox(card.Id) is { } to) moved.Add((card.Id, to));
        return (cards.Where(c => moved.All(m => m.Id != c.Id)).ToList(), moved);
    }

    string StartMoved(List<(string Id, string To)> moved)
    {
        if (moved.Count == 0) return "";
        var said = new List<string>();
        foreach (var (id, to) in moved)
            said.Add(StartQueued(id) is { } why ? $"Put {id} on {to}, but couldn't start it: {why}." : $"Put {id} on {to} and started it.");
        Root.ReloadAll();
        return string.Join(" ", said);
    }

    void DropMerged(IReadOnlyList<CardViewModel> cards, ListViewModel list, string? beforeId)
    {
        var root = Root;
        var stayed = new List<string>();
        var moved = 0;
        foreach (var group in cards.GroupBy(c => c.Board))
        {
            var row = group.Key;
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
