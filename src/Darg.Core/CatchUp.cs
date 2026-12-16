using System.Text;

namespace Darg.Core.Agents;

/// <summary>One thing in an agent's transcript as "Catch me up" reads it (WOR-0503): <see cref="Kind"/> is one of
/// <see cref="CatchUp"/>'s <c>You</c>, <c>Agent</c>, <c>Step</c>, <c>Note</c>.</summary>
public sealed record CatchUpEntry(string Kind, string Text);

/// <summary>"Catch me up" (WOR-0503): a few plain sentences on what an agent has done lately (its latest replies, the
/// commits it made, what it still asks the person). Read-only: it works from a copy of the transcript's words and
/// never writes to the transcript or the agent's record.</summary>
public static class CatchUp
{
    public const string You = "you", Agent = "agent", Step = "step", Note = "note";

    /// <summary>How many of the newest entries are read, and how much of each.</summary>
    public const int Recent = 30, PerEntry = 600;

    /// <summary>The newest <see cref="Recent"/> entries, one line each, oldest first.</summary>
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

    /// <summary>The commit steps among <paramref name="entries"/> (a <c>git commit</c> command), as the step's own words.</summary>
    public static IReadOnlyList<string> Commits(IReadOnlyList<CatchUpEntry> entries) =>
        entries.Where(e => e.Kind == Step && e.Text.Contains("git commit", StringComparison.OrdinalIgnoreCase))
               .Select(e => Squash(e.Text, 160)).ToList();

    /// <summary>What Haiku is asked: a few sentences for someone who has been away.</summary>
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

    /// <summary>The summary without a model: how many steps, the last thing the agent said, commits and open questions.</summary>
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

    /// <summary>Haiku's few sentences, or <see cref="Fallback"/> when it can't be asked or says nothing. Never throws.</summary>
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
