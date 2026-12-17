using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    Dictionary<string, SameId>? _sameIds;
    List<SameId> _sameIdList = [];
    Dictionary<string, BoardCard>? _sameIdsFrom;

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

    internal SameId? SameIdOf(string cardFile) => SameIds().GetValueOrDefault(Path.GetFullPath(cardFile));

    string? FileOf(Card card) => _board is null ? null : Path.GetFullPath(Path.Combine(_board.Folder, "items", card.File));

    internal IReadOnlyList<SameIdChip> SameIdChipsFor(Card card)
    {
        if (FileOf(card) is not { } file || SameIdOf(file) is not { } same) return [];
        return same.Others(file).Select(o => new SameIdChip(SameId.Chip(o, SelectedBoard),
            $"{o.Card.Id} is also \"{o.Card.Title}\" in {o.Column} on {o.Board} ({o.File}). " +
            (same.IsNewest(file) ? "This one is the newer: Renumber it from its panel." : "That one is the newer: Renumber it from its panel."))).ToList();
    }

    string? SameIdsText()
    {
        if (_parent is not null) return null;
        SameIds();
        return SameId.Text(_sameIdList);
    }

    public async Task<string?> RenumberDuplicate(string cardFile)
    {
        await BlockersFresh();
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

public sealed record SameIdChip(string Chip, string Tip);

public partial class CardEditor
{
    public string SameIdText { get; private set; } = "";
    public bool HasSameId => SameIdText.Length > 0;
    public bool CanRenumber { get; private set; }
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

    [RelayCommand]
    async Task Renumber()
    {
        if (_card is null || _board.Folder is null) return;
        if (await _board.RenumberDuplicate(Path.Combine(_board.Folder, "items", _card.Card.File)) is { } error) { Error = error; return; }
        _board.Root.Editor = null;
    }
}
