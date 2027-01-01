using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;
public sealed record GateCard(string Category, int Count, string Title, string Description, IReadOnlyList<string> Labels);
public static partial class MistakeGate
{
    public const string Label = "mistakes";
    public const string ClassLabelPrefix = "gate:";

    public static string ClassLabel(string category) => ClassLabelPrefix + category;
    public static List<GateCard> Due(IReadOnlyList<Mistake> entries, IEnumerable<BoardCard> cards)
    {
        var existing = cards.Where(c => c.Card.Labels.Any(l => l.StartsWith(ClassLabelPrefix, StringComparison.OrdinalIgnoreCase))).ToList();
        var due = new List<GateCard>();
        foreach (var (category, count) in MistakeLog.Tally(entries))
        {
            if (count < MistakeLog.GateAt) continue;
            var label = ClassLabel(category);
            var mine = existing.Where(c => c.Card.Labels.Any(l => l.Equals(label, StringComparison.OrdinalIgnoreCase))).ToList();
            if (mine.Any(c => !c.Done)) continue;
            if (mine.Any(c => MadeAt(c.Card.Description) >= count)) continue;
            var inClass = entries.Where(e => e.Categories.Contains(category)).ToList();
            due.Add(new GateCard(category, count, $"Gate the mistake class {category}: it has come up {count} times", Describe(category, count, inClass), [Label, label]));
        }
        return due;
    }

    static int MadeAt(string description) =>
        MadeAtRx().Match(description) is { Success: true } m && int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public static string Describe(string category, int count, IReadOnlyList<Mistake> entries)
    {
        var lines = new List<string>
        {
            "**What is wanted:** `" + category + "` has reached " + count.ToString(CultureInfo.InvariantCulture) + " entries in the mistake log, so a rule written down has not held: fix the class, not the instance. " +
            "Fix it at the highest level that works, trying these in order and stopping at the first that can stop the mistake: " +
            "1. architecture (make the wrong thing impossible or unreachable); " +
            "2. types, or an analyzer or build check whose error message names the right way; " +
            "3. a test; " +
            "4. docs or a rule, last and only if nothing above can work. " +
            "Then prove the check fails: run it against one of the real past mistakes quoted below (put that mistake back, or replay its inputs) and show it go red, " +
            "then show it green with the fix. A check never seen failing is not a gate. " +
            "Finish by saying which rule text, memory or CLAUDE.md line the gate makes deletable, and delete it.",
            "",
            "**Where:** `" + MistakeLog.FileName + "` in the project's mistakes folder (the entries below), and wherever the gate belongs at the level you chose.",
            "",
            "**Done when:** the gate exists at the highest level that works and is shown failing on one of these real past mistakes and passing with the fix; " +
            "the card says which rule text it replaces and that text is deleted; the mistake log is untouched (entries are never edited).",
            "",
            "Made at " + count.ToString(CultureInfo.InvariantCulture) + " entries.",
            "",
            "The entries of `" + category + "`:",
        };
        foreach (var e in entries)
        {
            lines.Add("");
            lines.Add("> **" + e.Heading + "**");
            foreach (var line in e.Body.Split('\n')) lines.Add(line.Trim().Length == 0 ? ">" : "> " + line.TrimEnd('\r'));
        }
        return string.Join("\n", lines);
    }
    [GeneratedRegex(@"^Made at (\d+) entries\.", RegexOptions.Multiline)]
    private static partial Regex MadeAtRx();
}
