using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Two card files with one id (MER-0008): found across the project's boards from the blocker lookup's cards (so no
/// card file is read for it), each tile chipped "same id as …", the root's status line saying so once, and the newer card's
/// panel offering Renumber, which gives that one file the next free id (<see cref="CardRenumber.ApplyOne"/>).</summary>
public partial class BoardViewModel
{
    /// <summary>The project's duplicate ids by card file (full path), made with the lookup; null once it changes.</summary>
    Dictionary<string, SameId>? _sameIds;
    /// <summary>The list <see cref="_sameIds"/> was made from, in id order.</summary>
    List<SameId> _sameIdList = [];
    /// <summary>The lookup <see cref="_sameIds"/> was made from: it is made again when the lookup is.</summary>
    Dictionary<string, BoardCard>? _sameIdsFrom;

    /// <summary>The project's duplicate ids, by card file (the root's).</summary>
    Dictionary<string, SameId> SameIds()
    {
        var root = Root;
        var index = BlockIndex();
        if (root._sameIds is not null && ReferenceEquals(root._sameIdsFrom, index)) return root._sameIds;
        root._sameIdList = CardIndex.Duplicates(root.BlockCards());
        root._sameIdsFrom = index;
        return root._sameIds = root._sameIdList.SelectMany(d => d.Cards.Select(c => (c.File, d)))
            .ToDictionary(x => Path.GetFullPath(x.File), x => x.d, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The id this card file shares with other card files, or null.</summary>
    internal SameId? SameIdOf(string cardFile) => SameIds().GetValueOrDefault(Path.GetFullPath(cardFile));

    /// <summary>A card's full path on this row's board.</summary>
    string? FileOf(Card card) => _board is null ? null : Path.GetFullPath(Path.Combine(_board.Folder, "items", card.File));

    /// <summary>The chips for a tile: one per other card with its id.</summary>
    internal IReadOnlyList<SameIdChip> SameIdChipsFor(Card card)
    {
        if (FileOf(card) is not { } file || SameIdOf(file) is not { } same) return [];
        return same.Others(file).Select(o => new SameIdChip(SameId.Chip(o, SelectedBoard),
            $"{o.Card.Id} is also \"{o.Card.Title}\" in {o.Column} on {o.Board} ({o.File}). " +
            (same.IsNewest(file) ? "This one is the newer: Fix on the board's notice line, or Renumber in its panel, gives it the next free id." : "That one is the newer: Fix on the board's notice line, or Renumber in its panel, gives it the next free id."))).ToList();
    }

    /// <summary>The status line's words about the project's duplicate ids: the root row's only, so it is said once.</summary>
    string? SameIdsText()
    {
        if (_parent is not null) return null;
        SameIds();
        return SameId.Text(_sameIdList);
    }

    /// <summary>The status line, set by every pass (WOR-0274): a notice, else the duplicate ids with the Fix button, else the count.</summary>
    void ShowStatus()
    {
        _sameIdsLine = _notice is null ? SameIdsText() : null;
        Status = _notice ?? _sameIdsLine ?? CountText;
        OnPropertyChanged(nameof(ShowsFixSameIds));
    }

    /// <summary>The duplicate-ids line the last pass showed, or null.</summary>
    string? _sameIdsLine;

    /// <summary>The status line is saying the project has duplicate ids (and not an error set since), so it shows Fix.</summary>
    public bool ShowsFixSameIds => _sameIdsLine is not null && Status == _sameIdsLine;

    /// <summary>The banner's Fix (WOR-0274): every newer card of each duplicate id gets the next free id
    /// (<see cref="CardRenumber.FixAll"/>: its file, its board's order and, when the other is on another board, that board's
    /// Blocked by lines), read from disk first so a card fixed or deleted meanwhile is left alone; then the boards are read
    /// again and the line says what was done.</summary>
    [RelayCommand]
    public void FixSameIds()
    {
        var root = Root;
        // the person's click: read every board as it is now (the lookup only notices board.json changing, not a card renamed)
        var fresh = CardIndex.Duplicates(CardIndex.Read(_project.Boards));
        if (fresh.Count == 0) { root._notice = "No two cards share an id any more."; root.ReloadAll(); return; }
        var (done, errors) = CardRenumber.FixAll(fresh);
        var said = done.Select(d => $"{d.From} \"{d.Title}\" is now {d.To}").ToList();
        root._notice = (said.Count > 0 ? "Renumbered: " + string.Join("; ", said) + "." : "")
                       + (errors.Count > 0 ? (said.Count > 0 ? " " : "") + "Couldn't renumber " + string.Join("; ", errors) : "");
        root.ReloadAll();
    }

    /// <summary>Give the card in <paramref name="cardFile"/> the next free id (it must share its id with another card file and
    /// be the newer). Null when done, else why not.</summary>
    public string? RenumberDuplicate(string cardFile)
    {
        BlockersFresh();
        if (SameIdOf(cardFile) is not { } same) return "No other card has this one's id any more.";
        if (!same.IsNewest(cardFile)) return $"The newer {same.Id} is \"{same.Newest.Card.Title}\" on {same.Newest.Board}: renumber that one.";
        CardRenumbered done;
        try { done = CardRenumber.ApplyOne(cardFile, CardRenumber.NextFree(cardFile, same.Id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return $"Couldn't renumber {same.Id}: {e.Message}"; }
        Root._notice = $"{done.From} renumbered to {done.To}: \"{done.Title}\" had the same id as \"{same.Cards[0].Card.Title}\" on {same.Cards[0].Board}";
        ReloadAll();
        return null;
    }
}

/// <summary>A tile's "same id as …" chip (MER-0008) and its tooltip.</summary>
public sealed record SameIdChip(string Chip, string Tip);

/// <summary>The panel's same-id part (MER-0008): which other cards have this card's id, and, on the newer one, Renumber.</summary>
public partial class CardEditor
{
    /// <summary>The other cards with this one's id; empty when it has none.</summary>
    public string SameIdText { get; private set; } = "";
    public bool HasSameId => SameIdText.Length > 0;
    /// <summary>This is the newer of the cards with its id, so Renumber is offered.</summary>
    public bool CanRenumber { get; private set; }
    /// <summary>"Renumber to WOR-0012", or what the older card says instead.</summary>
    public string RenumberText { get; private set; } = "";

    void InitSameId()
    {
        if (_card is null || _board.Folder is null) return;
        var file = Path.GetFullPath(Path.Combine(_board.Folder, "items", _card.Card.File));
        if (_board.SameIdOf(file) is not { } same) return;
        SameIdText = $"{same.Id} is also the id of " + string.Join(" and ", same.Others(file).Select(o => $"\"{o.Card.Title}\" ({o.Column} on {o.Board})")) + ".";
        CanRenumber = same.IsNewest(file);
        if (CanRenumber)
        {
            try { RenumberText = $"Renumber to {CardRenumber.NextFree(file, same.Id)}"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RenumberText = "Renumber"; }
        }
        else RenumberText = "The other is newer: renumber it from its own panel.";
    }

    /// <summary>Give this card the next free id. The panel closes, as Block's does: the card's file has a new name.</summary>
    [RelayCommand]
    void Renumber()
    {
        if (_card is null || _board.Folder is null) return;
        if (_board.RenumberDuplicate(Path.Combine(_board.Folder, "items", _card.Card.File)) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }
}
