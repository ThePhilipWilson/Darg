using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class CardEditor
{
    public bool IsStoryCard { get; private set; }
    public IReadOnlyList<BlockerLink> StoryLinks { get; private set; } = [];
    public bool HasStoryLinks => StoryLinks.Count > 0;
    public string StoryHeading => StoryLinks.Count switch
    {
        0 => "Contains no cards yet (a Cards: line in the description names them)",
        1 => "Contains 1 card",
        var n => $"Contains {n} cards",
    };

    void InitStory()
    {
        if (_card is null || !_card.Card.IsStory) return;
        IsStoryCard = true;
        MakeStoryLinks();
    }

    void MakeStoryLinks()
    {
        if (_card is null) return;
        IReadOnlyList<BoardCard> all;
        try { all = _board.AllProjectCards(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = []; }
        StoryLinks = StoryCards.Of(_card.Card, all).Select(m => new BlockerLink(m.Id, m.Text, !m.Found, m.Card?.Done == true,
            new RelayCommand(() => _board.Root.OpenById(m.Card?.Card.Id ?? m.Id)))).ToList();
    }
}
