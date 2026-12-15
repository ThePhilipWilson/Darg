using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Card dependencies on the board (WOR-0172): a card's Blocked by ids are looked up across all the project's
/// boards, so a tile can name the blockers still open. The lookup is kept per board and never reads a card file itself
/// (WOR-0229): it takes every board from the reload pass that read them off the UI thread (<see cref="ReloadLater"/>), and
/// a row's board from the row's own read when a click reads it; a board.json changing on a board no row shows asks for a pass.</summary>
public partial class BoardViewModel
{
    /// <summary>One board's part of the lookup: its cards, and the board.json they were read with (write time and length,
    /// taken before the read; default when not known), so starting work reads again only a board changed since.</summary>
    sealed record BlockBoard(List<BoardCard> Cards, (DateTime, long) Stamp, IReadOnlyList<Column> Columns);

    /// <summary>Each board's cards by board name (the root's).</summary>
    readonly Dictionary<string, BlockBoard> _blockBoards = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every card of the project by id, made from <see cref="_blockBoards"/>; null once a part of it changes.</summary>
    Dictionary<string, BoardCard>? _blockIndex;
    /// <summary>Every board has been read once (before that, an id not found may be on a board not read yet, so it isn't
    /// warned of).</summary>
    bool _blockAllRead;
    DispatcherTimer? _blockDebounce;
    /// <summary>The root's (WOR-0300): how many board.json events the file watcher has seen (bumped on its thread) and the
    /// count the last pass caught up to. While equal, no board changed since the lookup was taken, so starting work waits
    /// for nothing.</summary>
    int _blockEvents, _blockSeen;
    /// <summary>How many times <see cref="BlockersFresh"/> waited for a pass before work started (WOR-0305; for the tests).</summary>
    public int FreshWaits => Root._freshWaits;
    int _freshWaits;
    /// <summary>How many times <see cref="MarkNeeds"/> ran over the cards and their agents (WOR-0322; for the tests).</summary>
    public int MarkNeedsRuns => Root._markNeedsRuns;
    int _markNeedsRuns;
    /// <summary>How many blocker card files <see cref="BlockersFresh"/> read again on their own (WOR-0304; for the tests).</summary>
    public int FreshRechecks { get; private set; }
    /// <summary>The watcher saw a board.json (or a board) change that no pass or walk has taken in yet.</summary>
    public bool BlockersDirty => Root._blockEvents != Root._blockSeen;
    /// <summary>Called from the file watcher's thread for any board.json event in the project.</summary>
    void NoteBoardEvent() => Interlocked.Increment(ref Root._blockEvents);

    /// <summary>The project's cards by id (the root's, shared by every row), made from what is already read.</summary>
    public Dictionary<string, BoardCard> BlockIndex()
    {
        var root = Root;
        if (root._blockIndex is not null) return root._blockIndex;
        using var timing = StallWatch.Shared.Section("Board.BlockIndex");
        return root._blockIndex = Blockers.Index(root.BlockCards());
    }

    /// <summary>Every card of the project as the lookup holds it, board by board in name order (as <see cref="CardIndex.Read"/>).</summary>
    List<BoardCard> BlockCards() =>
        _blockBoards.OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase).SelectMany(b => b.Value.Cards).ToList();

    /// <summary>Every card of the project as the lookup holds it (for the panel's Blocks and story lists). Reads nothing:
    /// when the watcher saw a change since, the panel asks <see cref="BlockersFresh"/> and draws its lists again once the
    /// pass lands (WOR-0305).</summary>
    public IReadOnlyList<BoardCard> AllProjectCards() => Root.BlockCards();

    /// <summary>The lookup may be behind the disk: the watcher saw a board change no pass has taken in, or not every board
    /// has been read yet.</summary>
    internal bool BlockersStale => _project.Boards is not null && (!Root._blockAllRead || Root.BlockersDirty);

    /// <summary>The board has cards with a Blocked by line, so its tiles depend on other cards (maybe on other boards).</summary>
    bool HasBlockedCards => _board?.AllCards.Any(c => c.BlockedBy.Count > 0) == true;

    static (DateTime, long) StampOf(string folder)
    {
        try { var f = new FileInfo(Path.Combine(folder, "board.json")); return f.Exists ? (f.LastWriteTimeUtc, f.Length) : default; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; }
    }

    /// <summary>This row read its board on the UI thread (the person's click): its part of the lookup is what it read.</summary>
    void BlockersRead()
    {
        if (_board is null || Folder is null) return;
        var root = Root;
        root._blockBoards[_board.Name] = new BlockBoard(CardIndex.Cards(_board.Name, _board), StampOf(Folder), _board.Columns);
        root._blockIndex = null;
    }

    /// <summary>A reload pass landed (the root's): every board is as it read them, but for <paramref name="keep"/>, rows read
    /// by a click since the pass began, whose parts are newer.</summary>
    void BlockersLanded(ProjectBoards all, IReadOnlyDictionary<string, (DateTime, long)> stamps, IEnumerable<string> keep, int passAt)
    {
        var kept = keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _blockBoards.Keys.Where(k => !kept.Contains(k)).ToList()) _blockBoards.Remove(gone);
        foreach (var board in all.Boards.Where(b => !kept.Contains(b.Name)))
            _blockBoards[board.Name] = new BlockBoard(CardIndex.Cards(board.Name, board), stamps.GetValueOrDefault(board.Name), board.Columns);
        _blockAllRead = true;
        _blockIndex = null;
        _blockSeen = passAt; // events before the pass began are in it; later ones stay dirty
        MarkNeeds();
    }

    /// <summary>The tabs of the boards holding a card whose agent needs the person are lit (WOR-0262), and the All tab when
    /// any is. Read from the boards in memory and the live agents, so nothing is read from disk.</summary>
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

    /// <summary>Before starting anything (WOR-0173), catch up with the boards as they are now. The blockers of
    /// <paramref name="starting"/> (the cards about to start) are read again from their own card files whatever the watcher
    /// has said (WOR-0304): a blocker moved the instant before, whose event hasn't arrived, or moved on a board in a synced
    /// .darg, where a move writes the card's Status and no board.json, is seen as it is (one small file per blocker). Then,
    /// while the watcher has seen no board change since the last pass (WOR-0300) and every blocker read that way, the lookup
    /// is current and this ends at once, so the start goes on in the same call. Else it waits for a pass begun from now
    /// (<see cref="NextPass"/>), which lists, stamps and reads the boards on a pool thread (WOR-0305: the walk this did on the
    /// UI thread stalled after a Work All moved many cards), and the start goes on once it has landed.</summary>
    internal Task BlockersFresh(IEnumerable<Card>? starting = null)
    {
        if (_project.Boards is null) return Task.CompletedTask;
        var stale = RecheckBlockers(starting);
        if (stale.Count == 0 && !BlockersStale) return Task.CompletedTask;
        Root._freshWaits++;
        return NextPass();
    }

    /// <summary>Read each blocker of <paramref name="starting"/> that the lookup holds again from its card file (WOR-0304) and
    /// put what it says in the lookup. Returns the boards of any that can't be read that way (the file gone or holding another
    /// card: moved to another board, renamed), for the caller to read whole.</summary>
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
            if (index.GetValueOrDefault(id) is not { } had) continue; // not on any board read: not counted as open anyway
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

    /// <summary>After a board was read again and drawn: other rows whose cards wait on cards are drawn again, since the
    /// card they wait on may be on this one.</summary>
    void RedrawBlockedRows()
    {
        foreach (var r in Root.Rows) if (r != this && r.HasBlockedCards) r.Apply();
    }

    /// <summary>A board.json changed anywhere in the project. One a row shows is the row's own watcher's to reload; one no row
    /// shows (a card moved on a board not showing, which may clear or reopen a blocker shown here) asks for a pass once the
    /// changes settle, which reads it off the UI thread and redraws the rows.</summary>
    void BoardJsonChanged(string path)
    {
        if (_parent is not null || _project.Boards is null) return;
        var name = Path.GetFileName(Path.GetDirectoryName(path));
        if (name is null || Rows.Any(r => string.Equals(r.SelectedBoard, name, StringComparison.OrdinalIgnoreCase))) return;
        _blockDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) =>
        {
            _blockDebounce!.Stop();
            if (!_disposed) ReloadLater();
        });
        _blockDebounce.Stop();
        _blockDebounce.Start();
    }

    /// <summary>The blockers to show on a card's tile: open ones, unknown ids and cycles (<see cref="BlockerState.Shows"/>).
    /// Until every board has been read once, an id not found isn't called unknown: its board may not be read yet.</summary>
    internal IReadOnlyList<BlockerState> BlockersFor(Card card)
    {
        if (!card.HasBlockers) return [];
        var index = BlockIndex();
        var all = Root._blockAllRead;
        return Blockers.Of(card, index).Where(b => b.Shows && (b.Found || all)).ToList();
    }
}

/// <summary>A card named in the panel's Blocked by or Blocks list: a link that opens it, with where it is.</summary>
public sealed record BlockerLink(string Id, string Text, bool IsWarning, bool Cleared, IRelayCommand Open)
{
    /// <summary>Waited on and not cleared, or a warning: drawn in the Warn colour; a cleared one is dim.</summary>
    public bool IsOpen => !Cleared || IsWarning;
}

/// <summary>The panel's Blocked by row (WOR-0172): the ids typed, and the cards named either way as links.</summary>
public partial class CardEditor
{
    /// <summary>The ids this card waits on, as typed (commas or spaces between them); written to its Blocked by line on Save.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string BlockedByText { get; set; } = "";
    /// <summary>Its blockers as they stand, each a link to the card: where it is, cleared or not, or what's wrong.</summary>
    public IReadOnlyList<BlockerLink> BlockedByLinks { get; private set; } = [];
    /// <summary>The cards that wait on this one, each a link.</summary>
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

    /// <summary>The lookup was behind the disk as the panel opened (WOR-0305): once a pass has read the boards off the UI
    /// thread, the Blocked by, Blocks and story lists are made again, if this panel is still open.</summary>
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
        BlockedByLinks = Blockers.Of(_card.Card, index).Where(b => !b.IsWait) // the Blocked reason has its own banner (WOR-0248)
            .Select(b => new BlockerLink(b.Id, b.Text, b.IsWarning, b.Cleared, OpenOf(b.Id))).ToList();
        // while this card is open (not in QA or done), what names it is still waiting on it
        var waiting = index.GetValueOrDefault(id) is not { } me || !Blockers.IsCleared(me);
        BlocksLinks = Blockers.Blocks(id, all).Select(c => new BlockerLink(c.Card.Id,
            $"{c.Card.Id}: {c.Card.Title} ({c.Column} on {c.Board}){(waiting ? ", waiting on this" : "")}", false, !waiting, OpenOf(c.Card.Id))).ToList();
    }

    /// <summary>Why what's typed can't be saved (the card naming itself), or null.</summary>
    string? BlockersError(string? cardId) =>
        cardId is not null && Blockers.ParseIds(BlockedByText).Contains(cardId, StringComparer.OrdinalIgnoreCase) ? $"{cardId} can't wait on itself." : null;

    /// <summary>Write what's typed to the card's Blocked by line, if it changed. Unknown ids are kept (the tile warns);
    /// the card itself is refused.</summary>
    void SaveBlockers(string folder, string cardId, IReadOnlyList<string> before)
    {
        var ids = Blockers.ParseIds(BlockedByText);
        if (ids.SequenceEqual(before, StringComparer.OrdinalIgnoreCase)) return;
        BoardStore.SetBlockedBy(_board.FileStore, folder, cardId, ids);
    }
}
