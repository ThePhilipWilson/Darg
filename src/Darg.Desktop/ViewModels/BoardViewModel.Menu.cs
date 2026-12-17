using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class CardViewModel
{
    internal IReadOnlyList<MoveTarget> Menu()
    {
        var cards = Board.MenuCards(this);
        var many = cards.Count > 1;
        var menu = new List<MoveTarget>();
        if (Agent is not null) menu.Add(new("Open its agent", OpenAgentCommand));
        var startable = cards.Where(c => c.CanStart).ToList();
        if (startable.Count > 0)
            menu.Add(many ? new($"▶ Work on {startable.Count} with agents", Board.WorkOnPickedCommand)
                : new(InQa ? "▶ Get it running for me to try" : "Work on this with an agent", WorkOnCommand));
        var qa = cards.Where(c => c.ShowRunQa).ToList();
        if (qa.Count > 0)
            menu.Add(new(many ? $"🧪 Run QA on {qa.Count} (an agent each checks it)" : "🧪 Run QA (an agent checks it)",
                new RelayCommand(() => { foreach (var c in qa) c.Board.StartQa(c); })));
        var review = cards.Where(c => c.Agent is null && (c.InQa || c.Board.InAttention(c.Card))).ToList();
        if (review.Count > 0)
        {
            menu.Add(new(many ? $"✓ Approve {review.Count}: move to done" : "✓ Approve: move to done", new RelayCommand(() =>
            {
                foreach (var c in review) if (c.Board.Approve(c.Id) is null) c.Board.Root.Approved?.Invoke(c.Id);
            })));
            menu.Add(new(many ? $"↩ Send {review.Count} back with notes…" : "↩ Send back with notes…", new RelayCommand(() => Board.OpenSendingBack(this, review))));
        }
        if (startable.Count > 0)
            menu.Add(many ? new($"✦ Improve {startable.Count} (an agent each fills it out)", Board.ImprovePickedCommand)
                : new("✦ Improve this card (an agent fills it out)", ImproveCommand));
        foreach (var f in startable.Count > 0 ? Board.FlowList() : [])
            menu.Add(new(many ? $"Run flow on {startable.Count}: {f.Name}" : "Run flow: " + f.Name,
                new RelayCommand(() => { foreach (var c in startable) c.Board.StartFlow(c, f); })));
        menu.AddRange(Board.QueueTargets(this, cards));
        var lists = _lists.Select(l => new MoveTarget(l.Name, new RelayCommand(() => Board.MoveCards(cards, l.Id, l.Name)))).ToList();
        if (lists.Count > 0) menu.Add(new("Move to state", null, lists));
        var free = cards.Where(c => c.Agent is null).ToList();
        var boards = Board.Root.Boards.Where(b => free.Any(c => c.Board.SelectedBoard != b))
            .Select(b => new MoveTarget(b, new RelayCommand(() => Board.MoveCardsToBoard(free, b)))).ToList();
        if (boards.Count > 0) menu.Add(new("Move to board", null, boards));
        return menu;
    }
}

public partial class BoardViewModel
{
    internal IReadOnlyList<CardViewModel> MenuCards(CardViewModel card) =>
        !card.IsPicked ? [card] : Root.Rows.SelectMany(r => r.Tiles()).Where(c => c.IsPicked).Distinct().ToList();

    internal void OpenSendingBack(CardViewModel card, IReadOnlyList<CardViewModel> cards)
    {
        var first = cards.Contains(card) ? card : cards[0];
        first.Board.Open(first);
        if (Root.Editor is { } editor) editor.SendBackAlso = cards.Where(c => c != first).ToList();
    }

    internal void MoveCards(IReadOnlyList<CardViewModel> cards, string listId, string listName)
    {
        if (cards.Count == 1 && cards[0].Board == this) { Move(cards[0], listId); return; }
        var stayed = new List<string>();
        var moved = 0;
        foreach (var group in cards.GroupBy(c => c.Board))
        {
            var row = group.Key;
            var to = row == this ? listId
                : row._board?.ListOrder().Where(l => l.Name.Equals(listName, StringComparison.OrdinalIgnoreCase)).Select(l => l.Id).FirstOrDefault();
            if (to is null)
            {
                stayed.AddRange(group.Select(c => $"{c.Id} ({row.SelectedBoard} has no {listName})"));
                continue;
            }
            row.Move(group.ToList(), to);
            moved += group.Count();
        }
        if (stayed.Count == 0) return;
        Root._notice = $"Moved {moved} to {listName}; left {string.Join(", ", stayed)} where {(stayed.Count == 1 ? "it was" : "they were")}";
        Root.Apply();
    }

    internal void MoveCardsToBoard(IReadOnlyList<CardViewModel> cards, string board)
    {
        if (cards.Count == 1) { cards[0].Board.MoveToBoard(cards[0], board); return; }
        if (_project.Boards is null) return;
        var to = Path.Combine(_project.Boards, board);
        var moved = new List<string>();
        var stayed = new List<string>();
        foreach (var c in cards)
        {
            if (c.Board.SelectedBoard == board) continue;
            if (c.Board.Folder is not { } from || AgentFor?.Invoke(c.Id) is not null) { stayed.Add($"{c.Id} (an agent holds it)"); continue; }
            try { BoardStore.Transfer(FileStore, from, to, c.Id); moved.Add(c.Id); }
            catch (Exception e) { stayed.Add($"{c.Id} ({e.Message})"); }
        }
        Root._notice = $"Moved {(moved.Count == 1 ? moved[0] : $"{moved.Count} cards")} to {board}" + (stayed.Count > 0 ? $"; left {string.Join(", ", stayed)}" : "");
        foreach (var row in cards.Select(c => c.Board).Distinct()) row.Reload();
        if (Root.Rows.FirstOrDefault(r => r.SelectedBoard == board) is { } target && !cards.Any(c => c.Board == target)) target.Reload();
    }
}
