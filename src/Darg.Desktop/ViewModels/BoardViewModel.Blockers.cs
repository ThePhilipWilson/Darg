using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    sealed record BlockBoard(List<BoardCard> Cards, (DateTime, long) Stamp, IReadOnlyList<Column> Columns);

    readonly Dictionary<string, BlockBoard> _blockBoards = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, BoardCard>? _blockIndex;
    bool _blockAllRead;
    IUiTimer? _blockDebounce;
    int _blockEvents, _blockSeen;
    public int FreshWaits => Root._freshWaits;
    int _freshWaits;
    public int MarkNeedsRuns => Root._markNeedsRuns;
    int _markNeedsRuns;
    public int FreshRechecks { get; private set; }
    public bool BlockersDirty => Root._blockEvents != Root._blockSeen;
    void NoteBoardEvent() => Interlocked.Increment(ref Root._blockEvents);

    public Dictionary<string, BoardCard> BlockIndex()
    {
        var root = Root;
        if (root._blockIndex is not null) return root._blockIndex;
        using var timing = StallWatch.Shared.Section("Board.BlockIndex");
        return root._blockIndex = Blockers.Index(root.BlockCards());
    }

    List<BoardCard> BlockCards() =>
        _blockBoards.OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase).SelectMany(b => b.Value.Cards).ToList();

    public IReadOnlyList<BoardCard> AllProjectCards() => Root.BlockCards();

    internal bool BlockersStale => _project.Boards is not null && (!Root._blockAllRead || Root.BlockersDirty);

    bool HasBlockedCards => _board?.AllCards.Any(c => c.BlockedBy.Count > 0) == true;

    static (DateTime, long) StampOf(IFileStore files, string folder)
    {
        try { var file = Path.Combine(folder, "board.json"); if (!files.Exists(file)) return default; var s = files.Stamp(file); return (new DateTime(s.WriteTicks, DateTimeKind.Utc), s.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; }
    }

    void BlockersRead()
    {
        if (_board is null || Folder is null) return;
        var root = Root;
        root._blockBoards[_board.Name] = new BlockBoard(CardIndex.Cards(_board.Name, _board), StampOf(FileStore, Folder), _board.Columns);
        root._blockIndex = null;
    }

    void BlockersLanded(ProjectBoards all, IReadOnlyDictionary<string, (DateTime, long)> stamps, IEnumerable<string> keep, int passAt)
    {
        var kept = keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _blockBoards.Keys.Where(k => !kept.Contains(k)).ToList()) _blockBoards.Remove(gone);
        foreach (var board in all.Boards.Where(b => !kept.Contains(b.Name)))
            _blockBoards[board.Name] = new BlockBoard(CardIndex.Cards(board.Name, board), stamps.GetValueOrDefault(board.Name), board.Columns);
        _blockAllRead = true;
        _blockIndex = null;
        _blockSeen = passAt;
        MarkNeeds();
    }

    public void MarkNeeds()
    {
        var root = Root;
        if (AgentFor is not { } agentFor) return;
        root._markNeedsRuns++;
        var any = false;
        foreach (var tab in root.Tabs)
        {
            var on = root._blockBoards.TryGetValue(tab.Name, out var b) && b.Cards.Any(c => agentFor(c.Card.Id) is { NeedsYou: true });
            tab.NeedsYou = on;
            any |= on;
        }
        root.AnyNeedsYou = any;
    }

    internal Task BlockersFresh(IEnumerable<Card>? starting = null)
    {
        if (_project.Boards is null) return Task.CompletedTask;
        var stale = RecheckBlockers(starting);
        if (stale.Count == 0 && !BlockersStale) return Task.CompletedTask;
        Root._freshWaits++;
        return NextPass();
    }

    HashSet<string> RecheckBlockers(IEnumerable<Card>? starting)
    {
        var stale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (starting is null) return stale;
        var root = Root;
        var ids = starting.SelectMany(c => c.BlockedBy).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return stale;
        var index = BlockIndex();
        using var timing = StallWatch.Shared.Section("Board.RecheckBlockers");
        foreach (var id in ids)
        {
            if (index.GetValueOrDefault(id) is not { } had) continue;
            if (!root._blockBoards.TryGetValue(had.Board, out var board)) { stale.Add(had.Board); continue; }
            root.FreshRechecks++;
            if (CardIndex.Recheck(FileStore, had, board.Columns) is not { } now) { stale.Add(had.Board); continue; }
            if (now.Column == had.Column && now.Card.Status == had.Card.Status
                && now.Card.BlockedBy.SequenceEqual(had.Card.BlockedBy, StringComparer.OrdinalIgnoreCase)) continue;
            root._blockBoards[had.Board] = board with { Cards = board.Cards.Select(c => ReferenceEquals(c, had) ? now : c).ToList() };
            root._blockIndex = null;
            index = BlockIndex();
        }
        return stale;
    }

    void RedrawBlockedRows()
    {
        foreach (var r in Root.Rows) if (r != this && r.HasBlockedCards) r.Apply();
    }

    void BoardJsonChanged(string path)
    {
        if (_parent is not null || _project.Boards is null) return;
        var name = Path.GetFileName(Path.GetDirectoryName(path));
        if (name is null || Rows.Any(r => string.Equals(r.SelectedBoard, name, StringComparison.OrdinalIgnoreCase))) return;
        _blockDebounce ??= Services.Timers.Create(TimeSpan.FromMilliseconds(500), () =>
        {
            _blockDebounce!.Stop();
            if (!_disposed) ReloadLater();
        });
        _blockDebounce.Stop();
        _blockDebounce.Start();
    }

    internal IReadOnlyList<BlockerState> BlockersFor(Card card)
    {
        if (!card.HasBlockers) return [];
        var index = BlockIndex();
        var all = Root._blockAllRead;
        return Blockers.Of(card, index).Where(b => b.Shows && (b.Found || all)).ToList();
    }
}

public sealed record BlockerLink(string Id, string Text, bool IsWarning, bool Cleared, IRelayCommand Open)
{
    public bool IsOpen => !Cleared || IsWarning;
}

public partial class CardEditor
{
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string BlockedByText { get; set; } = "";
    public IReadOnlyList<BlockerLink> BlockedByLinks { get; private set; } = [];
    public IReadOnlyList<BlockerLink> BlocksLinks { get; private set; } = [];
    public bool HasBlockedByLinks => BlockedByLinks.Count > 0;
    public bool HasBlocksLinks => BlocksLinks.Count > 0;

    void InitBlockers()
    {
        if (_card is null) return;
        BlockedByText = Blockers.Format(_card.Card.BlockedBy);
        MakeBlockerLinks();
        if (_board.BlockersStale) _ = RefreshLinksAfterPass();
    }

    async Task RefreshLinksAfterPass()
    {
        try { await _board.BlockersFresh(); }
        catch (Exception e) { Error = e.Message; return; }
        if (_board.Root.Editor != this || _card is null) return;
        MakeBlockerLinks();
        OnPropertyChanged(nameof(BlockedByLinks)); OnPropertyChanged(nameof(HasBlockedByLinks));
        OnPropertyChanged(nameof(BlocksLinks)); OnPropertyChanged(nameof(HasBlocksLinks));
        if (IsStoryCard)
        {
            MakeStoryLinks();
            OnPropertyChanged(nameof(StoryLinks)); OnPropertyChanged(nameof(HasStoryLinks)); OnPropertyChanged(nameof(StoryHeading));
        }
    }

    void MakeBlockerLinks()
    {
        if (_card is null) return;
        IReadOnlyList<BoardCard> all;
        try { all = _board.AllProjectCards(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = []; }
        var index = Blockers.Index(all);
        var id = _card.Id;
        IRelayCommand OpenOf(string target) => new RelayCommand(() => _board.Root.OpenById(target));
        BlockedByLinks = Blockers.Of(_card.Card, index).Where(b => !b.IsWait)
            .Select(b => new BlockerLink(b.Id, b.Text, b.IsWarning, b.Cleared, OpenOf(b.Id))).ToList();
        var waiting = index.GetValueOrDefault(id) is not { } me || !Blockers.IsCleared(me);
        BlocksLinks = Blockers.Blocks(id, all).Select(c => new BlockerLink(c.Card.Id,
            $"{c.Card.Id}: {c.Card.Title} ({c.Column} on {c.Board}){(waiting ? ", waiting on this" : "")}", false, !waiting, OpenOf(c.Card.Id))).ToList();
    }

    string? BlockersError(string? cardId) =>
        cardId is not null && Blockers.ParseIds(BlockedByText).Contains(cardId, StringComparer.OrdinalIgnoreCase) ? $"{cardId} can't wait on itself." : null;

    void SaveBlockers(string folder, string cardId, IReadOnlyList<string> before)
    {
        var ids = Blockers.ParseIds(BlockedByText);
        if (ids.SequenceEqual(before, StringComparer.OrdinalIgnoreCase)) return;
        BoardStore.SetBlockedBy(_board.FileStore, folder, cardId, ids);
    }
}
