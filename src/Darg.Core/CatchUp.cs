using System.Text;

namespace Darg.Core.Agents;

public sealed record CatchUpEntry(string Kind, string Text);

public static class CatchUp
{
    public const string You = "you", Agent = "agent", Step = "step", Note = "note";

    public const int Recent = 30, PerEntry = 600;

    public static string Digest(IReadOnlyList<CatchUpEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries.Skip(Math.Max(0, entries.Count - Recent)))
        {
            var t = Squash(e.Text, PerEntry);
            if (t.Length > 0) sb.Append(Label(e.Kind)).Append(": ").AppendLine(t);
        }
        return sb.ToString().TrimEnd();
    }

    public static IReadOnlyList<string> Commits(IReadOnlyList<CatchUpEntry> entries) =>
        entries.Where(e => e.Kind == Step && e.Text.Contains("git commit", StringComparison.OrdinalIgnoreCase))
               .Select(e => Squash(e.Text, 160)).ToList();

    public static string Prompt(IReadOnlyList<CatchUpEntry> entries, IReadOnlyList<string> openQuestions, string state)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Below is the recent transcript of an AI coding agent working for Philip, who has been away. " +
                      "Tell him in 3 to 5 plain sentences what it has done lately, any commits it made, and whether it is " +
                      "waiting on him for anything. Say only what the transcript shows; do not guess. No headings, no bullet " +
                      "points, no markdown. Reply with the sentences and nothing else.");
        sb.AppendLine().Append("The agent is now: ").AppendLine(state);
        if (openQuestions.Count > 0) sb.AppendLine("It is waiting on him to answer: " + string.Join(" / ", openQuestions));
        sb.AppendLine().AppendLine("Transcript (oldest first):").Append(Digest(entries));
        return sb.ToString();
    }

    public static string Fallback(IReadOnlyList<CatchUpEntry> entries, IReadOnlyList<string> openQuestions, string state)
    {
        var recent = entries.Skip(Math.Max(0, entries.Count - Recent)).ToList();
        if (recent.Count == 0) return "Nothing to catch up on yet: this agent hasn't said or done anything.";
        var parts = new List<string>();
        var steps = recent.Count(e => e.Kind == Step);
        var last = recent.LastOrDefault(e => e.Kind == Agent && e.Text.Trim().Length > 0);
        if (last is not null) parts.Add($"Its last reply: \"{Squash(last.Text, 280)}\"");
        if (steps > 0) parts.Add($"Recently it has taken {steps} step{(steps == 1 ? "" : "s")}.");
        var commits = Commits(recent);
        if (commits.Count > 0) parts.Add($"It made {commits.Count} commit{(commits.Count == 1 ? "" : "s")}.");
        parts.Add(openQuestions.Count > 0 ? "It is waiting on you: " + string.Join(" / ", openQuestions.Select(q => Squash(q, 200))) : $"Now: {state}.");
        return string.Join(" ", parts);
    }

    public static async Task<string> Make(IReadOnlyList<CatchUpEntry> entries, IReadOnlyList<string> openQuestions, string state,
        TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        if (entries.Count == 0) return Fallback(entries, openQuestions, state);
        var reply = await Haiku.Ask(Prompt(entries, openQuestions, state), timeout ?? TimeSpan.FromSeconds(60), launcher);
        var text = reply?.Trim();
        return string.IsNullOrEmpty(text) ? Fallback(entries, openQuestions, state) : text;
    }

    static string Label(string kind) => kind switch { You => "Philip", Agent => "Agent", Step => "Step", _ => "Note" };

    static string Squash(string text, int max)
    {
        var t = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length > max ? t[..max] + "…" : t;
    }
}
