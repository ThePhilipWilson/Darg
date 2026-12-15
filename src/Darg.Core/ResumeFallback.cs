using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

/// <summary>AGE-0002: a saved agent whose Claude conversation won't resume starts a fresh session from its transcript
/// instead of failing (design in docs/design/agents-and-fettle-chats-travel.md, When resume fails).
///
/// The failure class, each case seen on a <c>--resume</c> only, before its first turn has ended well:
/// <list type="bullet">
/// <item>no conversation at all: the agent has no session id saved (its first start never got one);</item>
/// <item>Claude refuses the session before one starts, ending its first turn with an error and no <c>init</c>. Recorded on
/// Claude Code 2.1.326, 2026-11-29: a made-up UUID gives a <c>result</c> line with <c>subtype: error_during_execution</c>,
/// <c>num_turns: 0</c>, no <c>result</c> text and <c>errors: ["No conversation found with session ID: &lt;id&gt;"]</c>, the
/// same line on stderr and exit code 1, all before any message is read; an id that isn't a UUID gives the same shape with
/// <c>"Error: --resume requires a valid session ID or session title when used with --print. …"</c>;</item>
/// <item>Claude exits non-zero before a session starts with no result line at all (stderr only; not a process Windows
/// couldn't start, WOR-0416, which is started again);</item>
/// <item>the session starts (<c>init</c>) but its first turn ends in an error about the session or conversation (a
/// conversation file it can't read).</item>
/// </list>
/// A usage limit is not in it (that turn waits for the reset), nor is an error after <c>init</c> that says nothing about
/// the session (an API error: resuming again works).</summary>
public static class ResumeFallback
{
    /// <summary>Words an error about the conversation itself uses, read only after a resumed session has started.</summary>
    static readonly Regex AboutSession = new(@"\b(session|conversation|transcript|resume|resum(ed|ing))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Why a resumed session's first turn, ending in an error, means the conversation won't carry on; null when it
    /// isn't that (a turn that went well, or an error that a resume again could get past).</summary>
    /// <param name="started">The session sent its <c>init</c> (a session started) before the turn ended.</param>
    public static string? RefusedTurn(bool started, bool isError, string text)
    {
        if (!isError) return null;
        var why = OneLine(text);
        if (!started) return why.Length > 0 ? why : "Claude refused the session";
        return AboutSession.IsMatch(why) ? why : null;
    }

    /// <summary>Why a resumed session's process ending means the conversation won't carry on; null when it isn't that (a
    /// clean exit, or one after the session had started, which is a session dying rather than refusing).</summary>
    /// <remarks>WOR-0416: a process Windows couldn't start (<see cref="StartFailure"/>: 0xC0000142 on a machine short of
    /// memory, an exit code outside 0 to 255 with nothing said) never read the conversation, so it refused nothing:
    /// <see cref="AgentSession"/> starts it again, and one that still dies ends the session, to be resumed again later.</remarks>
    public static string? RefusedExit(bool started, int exitCode, string stderr)
    {
        if (started || exitCode == 0 || StartFailure.Is(exitCode, null, stderr)) return null;
        var line = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        return line.Length > 0 ? OneLine(line) : $"Claude exited ({exitCode}) before the session started";
    }

    /// <summary>What the fresh session carries when the resume had no message of its own to pass on.</summary>
    public const string CarryOn = "Carry on with what you were doing where you left off.";

    /// <summary>The reason given when the agent has no session id at all.</summary>
    public const string NoSession = "it has no Claude conversation saved";

    /// <summary>The transcript's line saying why it started again.</summary>
    public static string Note(string why, string transcript) =>
        $"Couldn't resume: {why}; started fresh from the transcript ({transcript}).";

    /// <summary>Where an agent's transcript goes when it falls back: <c>transcript.md</c> in the agent's own folder beside its record (<c>.darg/agents/&lt;id&gt;/transcript.md</c>), so it goes where the agent
    /// goes and forgetting the agent deletes it.</summary>
    public static string TranscriptFile(string folder, string id) => Path.Combine(AgentStore.AgentFolder(folder, id), "transcript.md");

    /// <summary>A saved agent's transcript as markdown: the person's messages and the agent's replies whole, a line per tool
    /// step and per note. What the Agents view showed, not the tool output.</summary>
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

    /// <summary>How many of the last exchanges the opening quotes, and how much of each message.</summary>
    public const int Exchanges = 3, QuoteChars = 1200;

    /// <summary>The fresh session's first message, as the plan's last Question settled (Philip, 2026-11-24): the transcript
    /// as a file, named here with the last few exchanges quoted, then what the person had just sent.</summary>
    public static string Opening(string transcript, string why, IReadOnlyList<ItemRecord> items, string message)
    {
        var sb = new StringBuilder();
        sb.Append("Your earlier Claude conversation couldn't be resumed (").Append(why).Append("), so this is a fresh session carrying on its work. ");
        sb.Append("Everything said before is in ").Append(transcript)
          .Append(": the person's messages, your replies and a line per tool step (not the tool output). Read as much of it as you need, ")
          .Append("and check the state of the files rather than assuming your earlier steps finished.\n");
        // from the start of the last few exchanges: each starts with the person's message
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

    /// <summary>What a saved agent whose folder doesn't exist on this machine says instead of starting: which branch's
    /// worktree or which repo is missing. Nothing is started.</summary>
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
