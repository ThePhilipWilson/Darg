using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public static class ResumeFallback
{
    static readonly Regex AboutSession = new(@"\b(session|conversation|transcript|resume|resum(ed|ing))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string? RefusedTurn(bool started, bool isError, string text)
    {
        if (!isError) return null;
        var why = OneLine(text);
        if (!started) return why.Length > 0 ? why : "Claude refused the session";
        return AboutSession.IsMatch(why) ? why : null;
    }

    public static string? RefusedExit(bool started, int exitCode, string stderr)
    {
        if (started || exitCode == 0 || StartFailure.Is(exitCode, null, stderr)) return null;
        var line = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        return line.Length > 0 ? OneLine(line) : $"Claude exited ({exitCode}) before the session started";
    }

    public const string CarryOn = "Carry on with what you were doing where you left off.";

    public const string NoSession = "it has no Claude conversation saved";

    public static string Note(string why, string transcript) =>
        $"Couldn't resume: {why}; started fresh from the transcript ({transcript}).";

    public static string TranscriptFile(string folder, string id) => Path.Combine(AgentStore.AgentFolder(folder, id), "transcript.md");

    public static string Transcript(string name, string id, string cwd, string? cardId, string? oldSession, IEnumerable<ItemRecord> items, DateTime at)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(name).Append("\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"Agent {id}, working in {cwd}").Append(cardId is null ? "" : $", on card {cardId}").Append(".\n");
        sb.Append(CultureInfo.InvariantCulture, $"Its Claude conversation{(oldSession is null ? "" : $" (session {oldSession})")} couldn't be resumed on {at:yyyy-MM-dd HH:mm}, ")
          .Append("so this is what Darg kept of it: the person's messages, the agent's replies, a line per tool step (not the tool's output) and Darg's notes.\n");
        string? last = null;
        foreach (var i in items)
        {
            switch (i.Kind)
            {
                case "user":
                    sb.Append("\n## The person\n\n").Append(i.Text.Trim()).Append('\n');
                    last = "user";
                    break;
                case "text":
                    if (last != "agent") sb.Append("\n## The agent\n");
                    sb.Append('\n').Append(i.Text.Trim()).Append('\n');
                    last = "agent";
                    break;
                case "tool":
                    if (last != "agent") sb.Append("\n## The agent\n\n");
                    else sb.Append('\n');
                    sb.Append("- ").Append(i.Name ?? "tool").Append(string.IsNullOrWhiteSpace(i.Summary) ? "" : ": " + OneLine(i.Summary, 200))
                      .Append(i.Bad ? " (failed)" : "").Append('\n');
                    last = "agent";
                    break;
                default:
                    if (string.IsNullOrWhiteSpace(i.Text)) break;
                    sb.Append("\n> Darg: ").Append(OneLine(i.Text, 300)).Append(i.Bad ? " (an error)" : "").Append('\n');
                    last = "note";
                    break;
            }
        }
        return sb.ToString();
    }

    public const int Exchanges = 3, QuoteChars = 1200;

    public static string Opening(string transcript, string why, IReadOnlyList<ItemRecord> items, string message)
    {
        var sb = new StringBuilder();
        sb.Append("Your earlier Claude conversation couldn't be resumed (").Append(why).Append("), so this is a fresh session carrying on its work. ");
        sb.Append("Everything said before is in ").Append(transcript)
          .Append(": the person's messages, your replies and a line per tool step (not the tool output). Read as much of it as you need, ")
          .Append("and check the state of the files rather than assuming your earlier steps finished.\n");
        var starts = items.Select((item, i) => (item, i)).Where(x => x.item.Kind == "user").Select(x => x.i).ToList();
        var from = starts.Count > Exchanges ? starts[^Exchanges] : 0;
        var quoted = items.Skip(from).Where(i => i.Kind is "user" or "text").ToList();
        if (quoted.Count > 0)
        {
            sb.Append("\nThe last exchanges:\n");
            foreach (var i in quoted)
                sb.Append('\n').Append(i.Kind == "user" ? "The person: " : "You: ").Append(Quote(i.Text)).Append('\n');
        }
        sb.Append("\nThe person's new message:\n\n").Append(message);
        return sb.ToString();
    }

    public static string MissingFolder(string cwd)
    {
        var parts = cwd.Replace('\\', '/').TrimEnd('/').Split('/');
        var at = Array.FindLastIndex(parts, p => p == "worktrees");
        if (at > 0 && parts[at - 1] == ".claude" && at + 1 < parts.Length)
            return $"Its folder {cwd} isn't on this machine: it is the worktree of branch {parts[at + 1]} of the repo in {string.Join("/", parts[..(at - 1)])}. "
                 + "Fetch that branch and add the worktree there to carry it on. Nothing was started.";
        return $"Its folder {cwd} isn't on this machine: clone the repo {parts[^1]} there to carry it on. Nothing was started.";
    }

    static string Quote(string text)
    {
        var t = text.Trim();
        return t.Length > QuoteChars ? t[..QuoteChars].TrimEnd() + " […]" : t;
    }

    static string OneLine(string s, int max = 400)
    {
        var line = string.Join(" ", s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return line.Length > max ? line[..max].TrimEnd() + "…" : line;
    }
}
