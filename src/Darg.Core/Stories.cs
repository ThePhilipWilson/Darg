using System.Globalization;
namespace Darg.Core.Boards;

public static class Stories
{
    public static string? Folder(ProjectConfig project) =>
        string.IsNullOrWhiteSpace(project.Docs) ? null : Path.Combine(project.Docs, "Stories");

    public static List<Card> ToWrap(IEnumerable<Card> doneColumn, IEnumerable<string> busy)
    {
        var skip = busy.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return doneColumn.Where(c => !c.IsStory && !skip.Contains(c.Id)).ToList();
    }

    public static string Prompt(string projectName, string boardFolder, Column done, IReadOnlyList<Card> cards, IReadOnlyList<Card> stories,
        IReadOnlyList<string> busy, string? storiesFolder, string? reportsFolder, IReadOnlyList<string> repos,
        CommitRule? boardCommits = null, CommitRule? docsCommits = null, IReadOnlyList<string>? plans = null, TimeProvider? clock = null,
        IReadOnlyList<Card>? allInDone = null)
    {
        var today = (clock ?? TimeProvider.System).GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var topRank = (allInDone ?? [.. cards, .. stories]).Select(c => c.Rank).OfType<string>().OrderBy(r => r, StringComparer.Ordinal).FirstOrDefault();
        var storyRank = CardRank.Before(topRank);
        var boardName = Path.GetFileName(boardFolder.TrimEnd('\\', '/'));
        var lines = new List<string>
        {
            $"Wrap up the {done.Name} column of the {projectName} board in {boardFolder} (your working folder) into stories, " +
            $"so {done.Name} holds a few stories rather than every card ever finished.",
            "",
            $"The cards to wrap up ({cards.Count}): " + string.Join("; ", cards.Select(c => $"{c.Id} {c.Title}")) + ".",
        };
        if (stories.Count > 0)
            lines.Add($"Stories already in {done.Name}, which a card can join: " + string.Join("; ", stories.Select(c => $"{c.Id} {c.Title}")) + ".");
        lines.AddRange([
            "",
            "1. Read each card's file in items/. " +
            (reportsFolder is not null ? $"Read its report in {reportsFolder} (file names end with the card id) for what was done and what was left. " : "") +
            (repos.Count > 0 ? $"Find its commits with git log --grep=<card id> in {string.Join(", ", repos)}. " : "") +
            "Don't change any code.",
            "2. Group them into stories: a story is one piece of work someone would name in a line (a feature, an area of the app, " +
            "a run of fixes to one thing), usually 3 to 15 cards. Every card goes in exactly one story. " +
            (stories.Count > 0 ? "Put a card in an existing story when it fits rather than making a near-copy. " : "") +
            "A card that fits nowhere can be a story of its own, or stay in the column if it's still being talked about.",
            "3. Ask me with AskUserQuestion before changing anything. Put the proposal in the question itself, since I may only see " +
            "the question: each story's name, one line on what it is, and its card ids. Make your proposal the first option, marked " +
            $"(Recommended); add one real alternative (fewer, bigger stories, or a different cut) and a \"Leave {done.Name} as it is\" option.",
            "4. Then, for each story:",
        ]);
        if (storiesFolder is not null)
            lines.Add(
                $"   - Its doc: {storiesFolder.Replace('\\', '/')}/<story name>.md (make the folder if needed; an existing story's doc is " +
                "added to, not rewritten). Obsidian properties between --- lines: type: story, card: <the story card's id>, " +
                $"cards: <the card ids, space-separated>, updated: {today}. Then # <story name>, a paragraph or two on what was built and how " +
                "it works now (written for someone who wasn't there, from the cards, reports and commits, not a list of tickets), " +
                "## Cards (each: id, title, one line on what it did, its short commit ids) and ## Left (open threads the reports name, or None)." +
                (plans is { Count: > 0 } ? $" Plans: these plan files hold some of the cards ({string.Join("; ", plans.Select(p => p.Replace('\\', '/')))}). " +
                    "A story whose cards came from a plan gets a property plan: <the plan's file name without .md> and a line Plan: <its full path> under the heading, " +
                    "so the plan says what was meant and the story what was made. Don't edit the plan." : ""));
        lines.AddRange([
            "   - Its card, made with the Darg API's new-card, which picks its id, writes its file and gives it its Done line: " +
            "POST $DARG_API/new-card with the JSON {\"project\": \"" + projectName + "\", \"board\": \"" + boardName + "\", \"column\": \"done\", " +
            "\"type\": \"Story\", \"title\": \"<story name>\", \"description\": \"<the text below>\", \"rank\": \"" + storyRank + "\"}. " +
            "The rank is Darg's: it puts the story above every card in " + done.Name + ", so pass it as it is. " +
            "The title is the story name. The description is a short paragraph on what the story is, " +
            (storiesFolder is not null ? "a line Doc: <the doc's full path>, " : "the write-up the doc would hold (what was built, ## Cards, ## Left) in place of a doc, ") +
            "and a line Cards: <the card ids, comma-separated>. An existing story's card gets the new ids added to its Cards line, by editing its description.",
            "   - Each of its cards goes to Completed: set its Status line to Completed (keep its Done date), add a line Story: <story id> " +
            "<story name> at the end of its description, and take its Rank line out, so Darg places it in Completed. " +
            "Its file stays in items/, unchanged otherwise.",
            "   - Don't renumber, rename or delete any card, and leave Story cards in the column: they are the stories.",
            "5. When you stop, list the stories and which cards went into each. Darg shows the board change as you make it.",
            "",
            boardCommits is { } b ? Commits.Describe(b, boardFolder) : $"In {boardFolder}, never commit or push.",
        ]);
        if (storiesFolder is not null)
            lines.Add(docsCommits is { } d ? Commits.Describe(d, storiesFolder) : $"In {storiesFolder}, never commit or push.");
        if (busy.Count > 0)
            lines.AddRange(["", $"Agents are working on {string.Join(", ", busy)} right now: leave those cards where they are."]);
        return string.Join(Environment.NewLine, lines);
    }
}
