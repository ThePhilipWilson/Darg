using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record Mistake(DateOnly? Date, string Title, string CaughtBy, IReadOnlyList<string> Categories, string Body)
{
    public string Heading => Date is { } d ? $"{d:yyyy-MM-dd}: {Title}" : Title;
}

public static partial class MistakeLog
{
    public const string FileName = "mistake_log.md";
    public const int GateAt = 3;

    public static string PathFor(string projectId, string instanceFolder, IFileStore? files = null) =>
        Path.Combine(ProjectData.Root(projectId.Length > 0 ? projectId : "default", instanceFolder, files), "mistakes", FileName);

    public static readonly string[] Categories =
    [
        "workflow-skip", "default-trust", "premature-claim", "plan-drift", "convention-miss",
        "scope-creep", "measurement-gap", "instruction-mishandled", "unauthorised-action",
        "shell-escaping", "destructive-git", "job-handling", "tool-misuse", "concurrent-work",
    ];

    /// <summary>A category the fixed list names. Anything else is shown as unknown, never counted as a new category.</summary>
    public static bool IsKnown(string category) => Categories.Contains(category, StringComparer.Ordinal);

    public static string Ensure(string path, string projectName, IFileStore files)
    {
        if (files.Exists(path)) return path;
        files.WriteAllText(path, Header(projectName));
        return path;
    }

    public static string Header(string projectName) =>
        $"""
        # {projectName} mistake log

        Append-only record of mistakes agents made (or were about to make) on {projectName}. Darg lists it under Mistakes and counts each category and class; {GateAt} of one category means a hook or gate is due, not another memory.

        **Never edit or delete past entries.** A correction to an entry goes in a new entry that names the old one.

        ## When to add an entry

        - The person corrects or redirects what the agent did, or repeats an instruction that didn't land
        - The person points out a CLAUDE.md, memory or workflow rule the agent didn't apply
        - The agent catches its own mistake mid-action (self-catches count)

        Skip routine clarifying questions.

        ## Schema

        ```
        ### YYYY-MM-DD: short descriptive title

        - **Caught by:** user | self | hook
        - **Category:** `one-of-the-categories-below`
        - **Class:** `a-specific-nameable-mistake`
        - **Trigger:** quote or paraphrase of what surfaced it
        - **What I did (or was about to do):** concrete, with file names, commands, phrasings
        - **What was wrong:** the failure, named as a failure mode
        - **Right behaviour:** what should have happened
        - **Rule violated:** the CLAUDE.md section, memory or plan; "None, new rule needed" is valid
        - **Notes:** suspected root cause, related entries, a gate to build if it recurs
        ```

        ## Categories

        {string.Join(Environment.NewLine, Categories.Select(c => $"- `{c}`"))}

        Use exactly one of these. The list is fixed: Darg shows any other word as unknown and does not count it as a category. If none fits, use the closest and say why in Notes.

        ## Class

        The Class line names the specific mistake in a lowercase-hyphenated slug (`attribution-footer`, `backslash-heredoc`, `checkout-over-uncommitted`), reusing an earlier entry's slug when it is the same mistake. The category says what kind of failure it was; the class says which one, and Darg counts by both.

        ## Entries

        """;

    public static List<Mistake> Read(string path, IFileStore files)
    {
        try { return files.Exists(path) ? Parse(files.ReadAllText(path)) : []; }
        catch (IOException) { return []; }
    }

    public static List<Mistake> Parse(string text)
    {
        var entries = new List<Mistake>();
        string? heading = null;
        var body = new List<string>();
        var fence = false;
        void Flush()
        {
            if (heading is not null) entries.Add(Make(heading, body));
            heading = null;
            body.Clear();
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal) || line.TrimStart().StartsWith("~~~", StringComparison.Ordinal)) fence = !fence;
            if (!fence && line.StartsWith("### ", StringComparison.Ordinal)) { Flush(); heading = line[4..].Trim(); continue; }
            if (!fence && (line.StartsWith("# ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal))) { Flush(); continue; }
            if (heading is not null) body.Add(line);
        }
        Flush();
        return entries;
    }

    static Mistake Make(string heading, List<string> body)
    {
        DateOnly? date = null;
        var title = heading;
        var m = HeadingRx().Match(heading);
        if (m.Success && DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            date = d;
            title = m.Groups[2].Value.Trim();
            if (title.Length == 0) title = heading;
        }
        var text = string.Join("\n", body).Trim('\n');
        return new Mistake(date, title, Field(body, "Caught by") ?? "", SplitCategories(Field(body, "Category")), text, SplitClass(Field(body, "Class")));
    }

    static string? Field(List<string> body, string name)
    {
        var rx = new Regex(@"^\s*[-*]\s*\*\*" + Regex.Escape(name) + @"\s*:?\*\*\s*:?\s*(.*)$", RegexOptions.IgnoreCase);
        foreach (var line in body)
            if (rx.Match(line) is { Success: true } m) return m.Groups[1].Value.Trim();
        return null;
    }

    public static string SplitClass(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : (Regex.Match(value, "`([^`]+)`") is { Success: true } m ? m.Groups[1].Value : value).Trim().Trim('`', '.', '*').Trim().ToLowerInvariant();

    public static IReadOnlyList<string> SplitCategories(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var ticks = Regex.Matches(value, "`([^`]+)`").Select(x => x.Groups[1].Value).ToList();
        IEnumerable<string> parts = ticks.Count > 0 ? ticks
            : Regex.Replace(value, @"\([^)]*\)?", " ").Split([',', '+', ';', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Select(p => p.Trim().Trim('`', '.', '*').Trim().ToLowerInvariant())
            .Where(p => p.Length > 0).Distinct().ToList();
    }

    public static List<(string Category, int Count)> Tally(IEnumerable<Mistake> entries) =>
        entries.SelectMany(e => e.Categories).GroupBy(c => c)
            .Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

    /// <summary>Entries per Class, most first; an entry with no Class line is left out.</summary>
    public static List<(string Class, int Count)> TallyClasses(IEnumerable<Mistake> entries) =>
        entries.Where(e => e.Class.Length > 0).GroupBy(e => e.Class)
            .Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

    public static string Briefing(string path) =>
        $"Mistake log: this project keeps one at {path}. When the person corrects or redirects you, repeats an instruction, " +
        "or points out a rule you didn't apply, or you catch your own mistake, append an entry to it in that turn, following the schema at its top " +
        "(a level-3 heading with the date and a short title, then Caught by, Category, Class, Trigger, What I did, What was wrong, Right behaviour, Rule violated, Notes). " +
        "Never edit past entries. Create the file with a heading and an Entries section if it is missing. Darg lists the log under Mistakes and counts the categories and classes. " +
        $"Category is exactly one of: {string.Join(", ", Categories)}; the list is fixed, so never invent one (Darg shows any other word as unknown): pick the closest. " +
        "Class is a lowercase-hyphenated slug naming the specific mistake (for example attribution-footer or backslash-heredoc): reuse a slug from an earlier entry when it is the same mistake.";

    public static string AskToLog(string path, string what) =>
        (what.Trim().Length == 0
            ? "Your last reply was a mistake. Work out what was wrong with it; if you can't tell, ask me with AskUserQuestion rather than guess. "
            : $"Your last reply was a mistake: {what.Trim()}\n\n") +
        $"Log it in the project's mistake log, {path}: append one entry following the schema at the top of that file " +
        $"(Caught by: user; Category one of the fixed list in the schema, the closest if none fits, and a Class slug naming the specific mistake). Then say in a line what you logged, and carry on from the correction.";

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})\s*(?:[:\-–—]\s*)?(.*)$")]
    private static partial Regex HeadingRx();
}
