using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public enum DecisionAction { Agent, Done, Back, Stay, Run }

public sealed record DecisionOption(string Label, string Description, DecisionAction Action, bool Recommended)
{
    public string ActionText => Action switch
    {
        DecisionAction.Done => "→ done",
        DecisionAction.Back => "→ send back",
        DecisionAction.Stay => "→ stays here",
        DecisionAction.Run => "→ Darg does it, then done",
        _ => "→ to the agent",
    };
}

public sealed partial record CardDecision(string Question, IReadOnlyList<DecisionOption> Options, string Context, string AskedBy)
{
    public const string Heading = "## Decision";
    public const string AnsweredHeading = "## Decision answered";

    public bool Valid => Question.Length > 0 && Options.Count >= 2;

    public bool Drafted => AskedBy.Contains("drafted", StringComparison.OrdinalIgnoreCase);

    public string? AgentId => AgentOf(AskedBy);

    public static string? AgentOf(string askedBy) => AgentIdRx().Match(askedBy) is { Success: true } m ? m.Groups[1].Value : null;

    public DecisionOption? OptionFor(string answer) =>
        Options.FirstOrDefault(o => o.Label.Equals(answer.Trim(), StringComparison.OrdinalIgnoreCase));

    public static CardDecision? Read(string cardText)
    {
        var body = OpenBody(cardText.Replace("\r\n", "\n"));
        return body.Length == 0 ? null : Parse(body);
    }

    static string OpenBody(string text) =>
        OpenSectionRx().Match(text) is { Success: true } m ? Regex.Replace(m.Value, @"^\n?##[^\n]*\n", "").Trim() : "";

    public static CardDecision Parse(string body)
    {
        string question = "", askedBy = "";
        var context = new StringBuilder();
        var options = new List<DecisionOption>();
        var inContext = false;
        foreach (var raw in body.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("#", StringComparison.Ordinal)) { inContext = false; continue; }
            if (FieldRx().Match(line) is { Success: true } f)
            {
                var value = f.Groups[2].Value.Trim();
                inContext = false;
                switch (f.Groups[1].Value.ToLowerInvariant())
                {
                    case "question": question = value; break;
                    case "asked by": askedBy = value; break;
                    case "context": context.Append(value); inContext = true; break;
                }
                continue;
            }
            if (BulletRx().Match(line) is { Success: true } b)
            {
                inContext = false;
                if (Option(b.Groups[1].Value) is { } o) options.Add(o);
                continue;
            }
            if (inContext && line.Trim().Length > 0) context.Append('\n').Append(line.Trim());
            else if (question.Length == 0 && options.Count == 0 && line.Trim().EndsWith('?')) question = line.Trim().Trim('*').Trim();
        }
        return new CardDecision(question, options, context.ToString().Trim(), askedBy);
    }

    static DecisionOption? Option(string text)
    {
        text = text.Trim();
        string label, rest;
        if (text.StartsWith("**", StringComparison.Ordinal) && text.IndexOf("**", 2, StringComparison.Ordinal) is var close and > 2)
        {
            label = text[2..close];
            rest = text[(close + 2)..];
        }
        else
        {
            var cut = PlainLabelEndRx().Match(text);
            label = cut.Success ? text[..cut.Index] : text;
            rest = cut.Success ? text[cut.Index..] : "";
        }
        var recommended = false;
        if (RecommendedRx().IsMatch(label)) { recommended = true; label = RecommendedRx().Replace(label, ""); }
        label = label.Trim().TrimEnd(':').Trim();
        if (label.Length == 0) return null;
        rest = rest.Trim();
        if (RecommendedLeadRx().Match(rest) is { Success: true } r) { recommended = true; rest = rest[r.Length..].Trim(); }
        var action = DecisionAction.Agent;
        if (ArrowRx().Match(rest) is { Success: true } a)
        {
            action = a.Groups[1].Value.ToLowerInvariant().Replace(" ", "") switch
            {
                "done" or "approve" or "approved" => DecisionAction.Done,
                "back" or "sendback" or "rework" => DecisionAction.Back,
                "stay" or "wait" or "leave" or "later" => DecisionAction.Stay,
                "run" => DecisionAction.Run,
                _ => DecisionAction.Agent,
            };
            rest = rest[a.Length..].Trim();
        }
        if (RecommendedLeadRx().Match(rest) is { Success: true } r2) { recommended = true; rest = rest[r2.Length..].Trim(); }
        rest = Regex.Replace(rest, @"^[:\-–—]+\s*", "");
        return new DecisionOption(label, rest.Trim(), action, recommended);
    }

    public string Format()
    {
        static string Act(DecisionAction a) => a switch { DecisionAction.Done => " → done", DecisionAction.Back => " → back", DecisionAction.Stay => " → stay", DecisionAction.Run => " → run", _ => "" };
        var sb = new StringBuilder(Heading).Append("\n\n");
        sb.Append("**Question:** ").Append(Question).Append('\n');
        if (AskedBy.Length > 0) sb.Append("**Asked by:** ").Append(AskedBy).Append('\n');
        sb.Append('\n');
        foreach (var o in Options)
            sb.Append("- **").Append(o.Label).Append("**").Append(o.Recommended ? " (recommended)" : "").Append(Act(o.Action))
              .Append(o.Description.Length > 0 ? ": " + o.Description : "").Append('\n');
        if (Context.Length > 0) sb.Append("\n**Context:** ").Append(Context).Append('\n');
        return sb.ToString();
    }

    public void WriteTo(IFileStore files, string file)
    {
        var raw = files.ReadAllText(file);
        var crlf = raw.Contains("\r\n");
        var text = raw.Replace("\r\n", "\n");
        var section = Format().TrimEnd('\n') + "\n";
        if (OpenSectionRx().Match(text) is { Success: true } open)
            text = text[..open.Index] + section + (open.Index + open.Length < text.Length ? "\n" : "") + text[(open.Index + open.Length)..].TrimStart('\n');
        else if (Regex.Match(text, @"(?:^|\n)##[ \t]+Description[ \t]*\n", RegexOptions.IgnoreCase) is { Success: true } d
                 && Regex.Match(text[(d.Index + d.Length)..], @"\n##[ \t]") is var next)
        {
            var at = next.Success ? d.Index + d.Length + next.Index + 1 : text.Length;
            var before = text[..at].TrimEnd('\n') + "\n\n";
            text = before + section + (at < text.Length ? "\n" + text[at..] : "");
        }
        else text = text.TrimEnd('\n') + "\n\n" + section;
        files.WriteAllText(file, crlf ? text.Replace("\n", "\r\n") : text);
    }

    public static CardDecision? Answer(IFileStore files, string file, string answer, string notes, DateTime when)
    {
        var raw = files.ReadAllText(file);
        var crlf = raw.Contains("\r\n");
        var text = raw.Replace("\r\n", "\n");
        if (OpenSectionRx().Match(text) is not { Success: true } open) return null;
        var decision = Parse(OpenBody(text));
        var body = open.Value.TrimEnd('\n');
        body = Regex.Replace(body, @"^##[ \t]+Decision[ \t]*$", $"{AnsweredHeading} {when:yyyy-MM-dd HH:mm}", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        body += $"\n\n**Answer:** {answer.Trim()} ({when:yyyy-MM-dd HH:mm})";
        if (notes.Trim().Length > 0) body += $"\n**Notes:** {notes.Trim()}";
        var after = text[(open.Index + open.Length)..];
        text = text[..open.Index] + body + "\n" + (after.Length > 0 ? "\n" + after.TrimStart('\n') : "");
        files.WriteAllText(file, crlf ? text.Replace("\n", "\r\n") : text);
        return decision;
    }

    public const string ItemRule =
        "Whenever something waits on me (a card's Decision section, an AskUserQuestion, a report's Left section), give each item about 30 words: " +
        "your pick, the evidence for it, the risk even when it is low, and what it changes for me. " +
        "Never a count in place of a list, and never mark anything done that still waits on me.";

    public static CardDecision ForInconclusive(string checker, string report, DateTime when)
    {
        var said = report.Trim();
        var context = $"The {checker} couldn't check all of it, so it said neither PASS nor FAIL." + (said.Length > 0 ? " Its report, at the end of its last message: " + Tail(said) : "");
        return new CardDecision($"The {checker} couldn't check this: what now?",
        [
            new DecisionOption("Check it myself and approve", "I try what it couldn't and the card goes to done", DecisionAction.Done, false),
            new DecisionOption("Send back with notes", "back to an agent for rework, with what I write", DecisionAction.Back, false),
            new DecisionOption("Make a card for the missing tooling", "an agent makes a follow-up card for what the check needed, and the card stays here", DecisionAction.Agent, true),
        ], context, $"Darg, the {checker}'s verdict was INCONCLUSIVE, {when:yyyy-MM-dd HH:mm}");
    }

    static string Tail(string report)
    {
        var flat = Regex.Replace(report, @"\s+", " ").Trim();
        return flat.Length <= 600 ? flat : "…" + flat[^600..];
    }

    public static string Rules(string attentionColumn) =>

        $"Before moving a card to {attentionColumn}, write what I have to decide into the card file as a section headed {Heading}, right below the description, " +
        "shaped like an AskUserQuestion: a line **Question:** with one specific question I can answer by picking (a decision, not a list of steps); " +
        "a line **Asked by:** agent and your agent id if you know it, then the date; then two to four options, one per line, as " +
        "- **Label** (recommended) → done: what it means. Mark exactly one (recommended). After the arrow say what picking it does: done (the card goes to done), " +
        "back (it is sent back for more work with my notes), stay (it stays for now), or leave the arrow out and my answer comes back to you as a message to act on. " +
        ItemRule + " " +
        "Last, a line **Context:** with only what I need to answer, in a sentence or two (the detail stays in How to check). " +
        "If the question is about how something looks, put a screenshot of it in the card as a markdown image with its full path, e.g. ![the panel](C:/path/shot.png): Darg shows it above the options, and a look okay question with nothing to look at is no use to me. " +
        "A card that lands there without one gets you a message asking for it. " +
        $"To move the card there, set its Status line to {attentionColumn} and take its Rank line out: Darg places it.";

    public static string Nudge(Card card, string file, string attentionColumn) =>
        $"{card.Id} is in {attentionColumn} but its card file has no {Heading} section, so I'd have to go investigating to see what you need from me. " +
        $"Card file: {file}. Add one now, and change nothing else. " + Rules(attentionColumn) + " " +
        "Then log this in the project's mistake log (Category: decision missing), as the briefing says.";

    public static string AnswerPreface(CardDecision d, string answer, string notes) =>
        "This card was in the attention column waiting on a decision from me, and I have answered it. " +
        $"The question: {d.Question}{Environment.NewLine}My answer: {answer.Trim()}" +
        (notes.Trim().Length > 0 ? $"{Environment.NewLine}My notes: {notes.Trim()}" : "") + Environment.NewLine + Environment.NewLine +
        "The card file keeps the question and answer under a Decision answered heading. Read its How to check section, if it has one, for the work so far, " +
        "carry on from there by my answer, and leave what already works alone.";

    public static string AnswerMessage(Card card, CardDecision d, string answer, string notes) =>
        $"From {card.Id}'s decision: you asked {d.Question}{Environment.NewLine}I picked: {answer.Trim()}" +
        (notes.Trim().Length > 0 ? $"{Environment.NewLine}Notes: {notes.Trim()}" : "") + Environment.NewLine +
        "The card is back in the working column. Carry on by my answer.";

    public static string DraftPrompt(Card card, string cardText, string attentionColumn) =>
        $"A card on a kanban board was moved to {attentionColumn}: the person has to decide something about it, but whoever moved it didn't say what. " +
        "From the card below, write the decision they face as one question they can answer by picking, with two to four short options. " +
        "Reply with only these lines, nothing before or after:\n" +
        "Question: the question, ending with a question mark\n" +
        "- Label (recommended) → done: what it means\n" +
        "- Label → back: what it means\n" +
        "- Label → stay: what it means\n" +
        "Context: one sentence of what they need to know to answer\n\n" +
        "Mark exactly one option (recommended). After the arrow: done moves the card to done, back sends it back for more work, stay leaves it, " +
        "and no arrow sends the answer to an agent to act on. Use only what the card says; if it doesn't say what was done, ask whether it is right as it stands.\n\n" +
        $"The card ({card.Id}: {card.Title}):\n\n" + (cardText.Length > 6000 ? cardText[..6000] : cardText);

    public static CardDecision? ParseDraft(string? reply, DateTime when)
    {
        if (reply is null) return null;
        var d = Parse(reply.Trim().Trim('`').Trim());
        if (!d.Valid || d.Options.Count > 4 || !d.Question.EndsWith('?') || d.Question.Length > 300) return null;
        if (d.Options.Any(o => o.Label.Length > 60 || o.Label.Contains('\n'))) return null;
        var lines = reply.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim().Trim('`')).Where(l => l.Length > 0).ToList();
        if (lines.Any(l => !FieldRx().IsMatch(l) && !BulletRx().IsMatch(l) && !(d.Context.Contains(l)))) return null;
        var first = d.Options.ToList().FindIndex(o => o.Recommended);
        d = d with { Options = d.Options.Select((o, i) => o with { Recommended = i == first }).ToList() };
        return d with { AskedBy = $"Darg, drafted from the card ({when:yyyy-MM-dd HH:mm}); check it" };
    }

    public static async Task<CardDecision?> Draft(Card card, string cardText, string attentionColumn, TimeSpan? timeout = null, IAgentLauncher? launcher = null, TimeProvider? time = null) =>
        ParseDraft(await Haiku.Ask(DraftPrompt(card, cardText, attentionColumn), timeout ?? TimeSpan.FromSeconds(60), launcher), (time ?? TimeProvider.System).GetLocalNow().DateTime);

    public static string WhyHere(string cardText)
    {
        var why = DecisionReport.Section(cardText, "Why it needs attention");
        if (why.Length > 0)
        {
            var parts = Regex.Split(why, @"\n(?=###\s)");
            var last = Regex.Replace(parts[^1], @"^###[^\n]*\n?", "").Trim();
            return Short(last.Length > 0 ? last : why);
        }
        var how = DecisionReport.Section(cardText, "How to check");
        return how.Length > 0 ? Short(how) : "";
    }

    static string Short(string s) { s = s.Trim(); return s.Length <= 400 ? s : s[..400].TrimEnd() + "…"; }

    [GeneratedRegex(@"^\s*\**\s*(Question|Asked by|Context)\s*\**\s*:\s*\**\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex FieldRx();
    [GeneratedRegex(@"^\s*(?:[-*+]|\d+[.)])\s+(?:\[[ xX]?\]\s*)?(.+)$")]
    private static partial Regex BulletRx();
    [GeneratedRegex(@"\s*(?:\(|\s→|\s?->|\s?=>|:|\s[–—]\s|\s-\s)")]
    private static partial Regex PlainLabelEndRx();
    [GeneratedRegex(@"\s*[\(\[]\s*recommended\s*[\)\]]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex RecommendedRx();
    [GeneratedRegex(@"^(?:[\(\[]\s*recommended\s*[\)\]]|[–—-]\s*recommended\b|,\s*recommended\b)", RegexOptions.IgnoreCase)]
    private static partial Regex RecommendedLeadRx();
    [GeneratedRegex(@"^(?:→|->|=>)\s*(send back|[a-z]+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ArrowRx();
    [GeneratedRegex(@"(?:^|(?<=\n))##[ \t]+Decision[ \t]*\n(?:.*?)(?=\n##[ \t]|\z)", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex OpenSectionRx();
    [GeneratedRegex(@"\bagent\s+([0-9a-f]{6,})\b", RegexOptions.IgnoreCase)]
    private static partial Regex AgentIdRx();
}
