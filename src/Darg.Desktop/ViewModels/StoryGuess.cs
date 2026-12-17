namespace Darg.Desktop.ViewModels;

public interface IStoryGuess
{
    Task<string?> Suggest(Card card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)> stories);
}
