using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    public QueuesViewModel? Queues { get => _parent is null ? field : _parent.Queues; set; }

    [RelayCommand]
    void NewQueue() => Queues?.BeginNew(SelectedBoard);

    public string? StartQueued(string id, string? profile = null, string? flowName = null)
    {
        if (_project.Boards is null || WorkOn is null) return "the project has no boards or agents";
        if (AgentFor?.Invoke(id) is not null) return null;
        if (FindQueued(id) is not { } found) return "no board has it";
        Flow? flow = null;
        if (flowName is not null)
        {
            flow = FlowList().FirstOrDefault(f => f.Name.Equals(flowName, StringComparison.OrdinalIgnoreCase));
            if (flow is null || RunFlow is null) return $"no flow {flowName}";
        }
        var row = Root.Rows.FirstOrDefault(r => r.SelectedBoard == found.Board);
        if (row?._board?.AllCards.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } card)
        {
            if (flow is not null) row.StartFlow(card, flow, show: false);
            else row.StartWork(card, [], show: false, reload: true, profile);
            return AgentFor?.Invoke(id) is null ? "no agent started" : null;
        }
        var folder = Path.Combine(_project.Boards, found.Board);
        try
        {
            var board = Root._all?.Boards.FirstOrDefault(b => b.Name.Equals(found.Board, StringComparison.OrdinalIgnoreCase)) ?? BoardStore.Load(FileStore, folder);
            if (flow is not null) RunFlow!(found.Card, found.File, flow, false);
            else WorkOn(found.Card, found.File, [], false, profile);
            var working = BulkStart.Working(board.Columns);
            var place = BoardStore.PlaceOf(found.Card.Status, board.Columns);
            if (working is not null && (place == Core.Boards.Board.Backlog || place == board.Columns[0].Id) && place != working.Id)
                BoardStore.Move(FileStore, folder, found.Card.Id, working.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return e.Message; }
        return AgentFor?.Invoke(id) is null ? "no agent started" : null;
    }

    BoardCard? FindQueued(string id)
    {
        if (Root._all is { } all)
            foreach (var b in all.Boards)
                if (b.AllCards.Any(c => c.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase))
                    && CardIndex.Cards(b.Name, b).FirstOrDefault(c => c.Card.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase)) is { } had
                    && CardIndex.Recheck(FileStore, had, b.Columns) is { } now)
                    return now;
        return CardIndex.Find(FileStore, _project.Boards, id);
    }

    internal string QueueKeyFor(string id) => string.Join(",", QueueChipsFor(id)) + "|" + string.Join(",", Queues?.Queues.Select(q => q.Name) ?? []);

    internal IReadOnlyList<string> QueueChipsFor(string id) => Queues?.ChipsFor(id) ?? [];

    internal IEnumerable<MoveTarget> QueueTargets(CardViewModel card, IReadOnlyList<CardViewModel> cards) => Queues is not { } queues ? []
        : queues.TargetsFor(cards.Select(c => c.Id).ToList(), cards.Select(c => c.Board.SelectedBoard ?? "").Distinct().ToList(), takeOutOnly: card.InDone);
}

public sealed partial class CardViewModel
{
    public IReadOnlyList<string> QueueChips => _queueChips ??= Board.QueueChipsFor(Id);
    IReadOnlyList<string>? _queueChips;
    public bool InQueue => QueueChips.Count > 0;
    public string QueueKey => _queueKey ??= Board.QueueKeyFor(Id);
    string? _queueKey;
}

public sealed partial class GhostTile(CardViewModel tile)
{
    public CardViewModel Tile { get; } = tile;
    public string Id => Tile.Id;
    public string Title => Tile.Title;
    public string QueueText => string.Join("  ", Tile.QueueChips);
    public string Tip => $"{Id} is queued ({QueueText}): its tile is in the queue's lane above the board. Click to open it.";
    [RelayCommand] void Open() => Tile.Board.Open(Tile);
}
