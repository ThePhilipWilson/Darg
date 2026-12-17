using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record TicketScore(int Stars, IReadOnlyList<string> Has, IReadOnlyList<string> Missing)
{
    public const int Max = 3;
    public bool Zero => Stars <= 0;
    public bool Red => Stars == 1;
    public bool Amber => Stars == 2;
    public bool Green => Stars >= Max;
    public string Colour => Green ? "green" : Amber ? "amber" : Red ? "red" : "black";
    public string Text => "★";
    public string Long => "★";
    public string Tip =>
        $"Ticket quality {Stars}/{Max}" +
        (Has.Count > 0 ? $"\nSays {string.Join(", ", Has)}." : "") +
        (Missing.Count > 0 ? $"\nDoesn't say {string.Join(", ", Missing)}: ✦ Improve this card fills it out." : "");
}

public static partial class TicketQuality
{
    public const string Wanted = "what's wanted", Where = "where it lives", Done = "when it's done";

    public const int WantedWords = 20;

    [GeneratedRegex(@"^\s*From a note on the wall.*$|!\[[^\]]*\]\([^)]*\)|<img[^>]*>", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Bookkeeping();

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’\-]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"^\s*#+\s*(?:Where|Files?|Location|Code)\b" +
                    @"|^\s*(?:[-*]\s*)?(?:\*\*|__)?(?:Where|Files?|Location)\b[^\n]{0,12}?:" +
                    @"|\b[\w.\-]+\.(?:cs|axaml|xaml|csproj|sln|md|ps1|psm1|py|js|mjs|ts|tsx|jsx|json|css|scss|html|yml|yaml|toml|xml|sh|bat|cmd|shader|uss|uxml|asset|prefab|unity)\b" +
                    @"|(?:\b[A-Za-z]:[/\\]|~[/\\]|\b(?:src|tools|tests|docs|Assets|Scripts)[/\\])[\w.\-/\\]+" +
                    @"|`[^`\n]{2,}`",
        RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex WhereMark();

    [GeneratedRegex(@"^\s*(?:[-*]\s*)?(?:#+\s*|\*\*|__)?(?:Done when|Done if|Definition of done|Acceptance|Expected|Steps to reproduce|Repro(?:duce)?|Success when)\b" +
                    @"|^\s*[-*]\s*\[[ xX]\]",
        RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex DoneMark();

    static readonly string[] WorkSections = ["How to check", "QA notes", "Decision", "Could not reproduce"];

    public static string TicketText(Card card) => TicketText(card.Description, card.Sections);

    public static string TicketText(string description, string sections)
    {
        var parts = new List<string> { description };
        foreach (var section in ("\n" + sections.Replace("\r\n", "\n")).Split("\n## ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var heading = section.Split('\n', 2)[0].Trim();
            if (!WorkSections.Any(w => heading.StartsWith(w, StringComparison.OrdinalIgnoreCase)))
                parts.Add("## " + section.Trim());
        }
        return string.Join("\n\n", parts);
    }

    public static TicketScore Score(Card card, bool onInbox = false) => Score(TicketText(card), card.Labels, onInbox);

    public const string Tagged = "a label (tag)", Placed = "a board of its own (it is on the default board)";

    public static TicketScore Score(string ticket, IReadOnlyList<string> labels, bool onInbox = false)
    {
        var s = Score(ticket);
        var missing = s.Missing.ToList();
        if (!labels.Any(l => !string.IsNullOrWhiteSpace(l))) missing.Add(Tagged);
        if (onInbox) missing.Add(Placed);
        return missing.Count == s.Missing.Count ? s : new TicketScore(Math.Min(s.Stars, TicketScore.Max - 1), s.Has, missing);
    }

    public const int Floor = 2;

    public const string Shape =
        "**What is wanted:** the change in a sentence or two (20 words or more in all); " +
        "**Where:** the files, folder or screen it lives in, as paths or names in backticks; " +
        "**Done when:** what shows it works, a line or a short list";

    public static TicketScore ScoreDescription(string description)
    {
        var text = (description ?? "").Replace("\r\n", "\n");
        var at = text.StartsWith("## ", StringComparison.Ordinal) ? 0 : text.IndexOf("\n## ", StringComparison.Ordinal);
        return at < 0 ? Score(TicketText(text, "")) : Score(TicketText(text[..at], text[at..]));
    }

    public static string? Refusal(string description)
    {
        var score = ScoreDescription(description);
        if (score.Stars >= Floor) return null;
        var missing = score.Missing.Select(m => m switch
        {
            Wanted => $"what's wanted ({WantedWords} words or more of description, besides the title)",
            Where => "where it lives (a **Where:** line naming files, a folder or the screen)",
            _ => "when it's done (a **Done when:** line)",
        });
        return $"Nothing was made: a new card needs at least {Floor} of {TicketScore.Max} for ticket quality (amber), and this description scores {score.Stars}. " +
               $"It doesn't say {string.Join("; ", missing)}. Write the description as {Shape}, then call new-card again.";
    }

    public static TicketScore Score(string ticket)
    {
        var text = Bookkeeping().Replace(ticket ?? "", " ");
        var has = new List<string>();
        var missing = new List<string>();
        void Mark(bool ok, string what) => (ok ? has : missing).Add(what);
        Mark(Word().Matches(text).Count >= WantedWords, Wanted);
        Mark(WhereMark().IsMatch(text), Where);
        Mark(DoneMark().IsMatch(text), Done);
        return new TicketScore(has.Count, has, missing);
    }
}
