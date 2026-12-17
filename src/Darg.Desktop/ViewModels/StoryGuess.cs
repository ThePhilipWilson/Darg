namespace Darg.Desktop.ViewModels;

/// <summary>What names the story board a card belongs on (WOR-0544): the app's own pick is Haiku's (<see cref="StoryBoards.Place"/>), so
/// a test hands in a fake through <see cref="DesktopSeams.StoryGuess"/> instead of the app asking a model.</summary>
public interface IStoryGuess
{
    /// <summary>The name of the board among <paramref name="stories"/> that <paramref name="card"/> is plainly part of, or null for none.</summary>
    Task<string?> Suggest(Card card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)> stories);
}
