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
        root._sameIdList = CardIndex.Duplicates(FileStore, root.BlockCards());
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
            (same.IsNewest(file) ? "This one is the newer: Renumber it from its panel." : "That one is the newer: Renumber it from its panel."))).ToList();
    }

    /// <summary>The status line's words about the project's duplicate ids: the root row's only, so it is said once.</summary>
    string? SameIdsText()
    {
        if (_parent is not null) return null;
        SameIds();
        return SameId.Text(_sameIdList);
    }

    /// <summary>Give the card in <paramref name="cardFile"/> the next free id (it must share its id with another card file and
    /// be the newer). Null when done, else why not.</summary>
    public async Task<string?> RenumberDuplicate(string cardFile)
    {
        await BlockersFresh(); // read off the UI thread when the watcher saw a change (WOR-0305)
        if (SameIdOf(cardFile) is not { } same) return "No other card has this one's id any more.";
        if (!same.IsNewest(cardFile)) return $"The newer {same.Id} is \"{same.Newest.Card.Title}\" on {same.Newest.Board}: renumber that one.";
        CardRenumbered done;
        try { done = CardRenumber.ApplyOne(FileStore, cardFile, CardRenumber.NextFree(FileStore, cardFile, same.Id)); }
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
            try { RenumberText = $"Renumber to {CardRenumber.NextFree(_board.FileStore, file, same.Id)}"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RenumberText = "Renumber"; }
        }
        else RenumberText = "The other is newer: renumber it from its own panel.";
    }

    /// <summary>Give this card the next free id. The panel closes, as Block's does: the card's file has a new name.</summary>
    [RelayCommand]
    async Task Renumber()
    {
        if (_card is null || _board.Folder is null) return;
        if (await _board.RenumberDuplicate(Path.Combine(_board.Folder, "items", _card.Card.File)) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }
}
