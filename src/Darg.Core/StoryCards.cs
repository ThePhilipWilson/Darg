using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record StoryMember(string Id, BoardCard? Card)
{
    public bool Found => Card is not null;
    public string Text => Card is not { } c ? $"{Id}: no board of this project has it"
        : $"{Id}: {c.Card.Title} ({c.Column}{(c.Board.Length > 0 ? " on " + c.Board : "")})";
}

public static class StoryCards
{
    static readonly Regex Id = new(@"\b([A-Za-z][A-Za-z0-9]*-\d+)\b");
    static readonly Regex CardsLine = new(@"^[ \t]*(?:[-*+][ \t]+)?(?:\*\*|__)?Cards(?:\*\*|__)?[ \t]*:(?:\*\*|__)?[ \t]*(.*)$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase);
    static readonly Regex StoryLine = new(@"^[ \t]*(?:[-*+][ \t]+)?(?:\*\*|__)?Story(?:\*\*|__)?[ \t]*:(?:\*\*|__)?[ \t]*\[?([A-Za-z][A-Za-z0-9]*-\d+)\b",
        RegexOptions.Multiline | RegexOptions.IgnoreCase);
    static readonly Regex SectionItem = new(@"^[ \t]*(?:[-*+]|\d+\.)[ \t]+(?:\*\*|__)?\[?([A-Za-z][A-Za-z0-9]*-\d+)\b", RegexOptions.Multiline);

    public static IReadOnlyList<string> Named(Card story)
    {
        var text = (story.Description + "\n" + story.Sections).Replace("\r\n", "\n");
        var ids = new List<string>();
        void Add(string id)
        {
            id = id.ToUpperInvariant();
            if (!id.Equals(story.Id, StringComparison.OrdinalIgnoreCase) && !ids.Contains(id)) ids.Add(id);
        }
        foreach (Match line in CardsLine.Matches(text))
            foreach (Match m in Id.Matches(line.Groups[1].Value)) Add(m.Groups[1].Value);
        if (CardsSection(text) is { } section)
            foreach (Match m in SectionItem.Matches(section)) Add(m.Groups[1].Value);
        return ids;
    }

    public static string? StoryOf(Card card)
    {
        var m = StoryLine.Match((card.Description + "\n" + card.Sections).Replace("\r\n", "\n"));
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    public static IReadOnlyList<StoryMember> Of(Card story, IReadOnlyList<BoardCard> all)
    {
        var index = Blockers.Index(all);
        var members = Named(story).Select(id => new StoryMember(id, index.GetValueOrDefault(id))).ToList();
        foreach (var c in all)
        {
            if (c.Card.Id.Equals(story.Id, StringComparison.OrdinalIgnoreCase)) continue;
            if (!story.Id.Equals(StoryOf(c.Card), StringComparison.OrdinalIgnoreCase)) continue;
            if (members.Any(m => m.Id.Equals(c.Card.Id, StringComparison.OrdinalIgnoreCase))) continue;
            members.Add(new StoryMember(c.Card.Id.ToUpperInvariant(), c));
        }
        return members;
    }

    static string? CardsSection(string text)
    {
        var m = Regex.Match("\n" + text, @"\n##[ \t]+Cards[ \t]*\n", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var rest = ("\n" + text)[(m.Index + m.Length)..];
        var next = rest.IndexOf("\n## ", StringComparison.Ordinal);
        return next >= 0 ? rest[..next] : rest;
    }
}
