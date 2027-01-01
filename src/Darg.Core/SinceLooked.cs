using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public sealed record SinceLanded(string Project, string ProjectName, string Card, string Title, string Outcome, string At, string Report);

public sealed record SinceStuck(string Project, string ProjectName, string Kind, string Name, string Why, string? Id = null, string? Card = null);

public sealed record SinceAnswer(DateTime Since, DateTime Now, IReadOnlyList<SinceLanded> Landed, IReadOnlyList<SinceStuck> Stuck,
    IReadOnlyList<NeedsYouItem> Waiting, string Next)
{
    public string Text => SinceLooked.TextOf(this);

    public JsonObject ToJson() => new()
    {
        ["since"] = SinceLooked.Stamp(Since),
        ["now"] = SinceLooked.Stamp(Now),
        ["landed"] = new JsonArray(Landed.Select(l => (JsonNode?)new JsonObject
        {
            ["project"] = l.Project, ["projectName"] = l.ProjectName, ["card"] = l.Card, ["title"] = l.Title,
            ["outcome"] = l.Outcome, ["at"] = l.At, ["report"] = l.Report,
        }).ToArray()),
        ["stuck"] = new JsonArray(Stuck.Select(s => (JsonNode?)new JsonObject
        {
            ["project"] = s.Project, ["projectName"] = s.ProjectName, ["kind"] = s.Kind, ["name"] = s.Name,
            ["why"] = s.Why, ["id"] = s.Id, ["card"] = s.Card,
        }).ToArray()),
        ["needsYou"] = new JsonArray(Waiting.Select(x => (JsonNode?)x.ToJson()).ToArray()),
        ["next"] = Next,
        ["text"] = Text,
    };
}

public static class SinceLooked
{
    public const int MostShown = 20;

    public static string Stamp(DateTime t) => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static DateTime? ParseSince(string? text) =>
        DateTime.TryParse(text?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? t : null;

    public static string OutcomeOf(AgentReport r)
    {
        var lines = r.Body.Replace("\r\n", "\n").Split('\n');
        var from = Array.FindIndex(lines, l => l.TrimStart().StartsWith("## Done", StringComparison.OrdinalIgnoreCase));
        var text = "";
        for (var i = from + 1; i < lines.Length && from >= 0; i++)
        {
            var l = lines[i].Trim();
            if (l.StartsWith("## ", StringComparison.Ordinal)) break;
            if (l.Length > 0) { text = l.TrimStart('-', '*', ' '); break; }
        }
        if (text.Length == 0)
            text = lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        if (end > 0) text = text[..(end + 1)];
        return text.Length > 200 ? text[..199].TrimEnd() + "…" : text;
    }

    public static bool Landed(AgentReport r, DateTime since)
    {
        if (r.Qa || r.Decision == DecisionReport.Pending) return false;
        if (!DateTime.TryParse(r.Date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at)) return false;
        return r.Date.Contains(':') ? at >= since : at.Date >= since.Date;
    }

    public static SinceLanded LandedOf(string project, string projectName, AgentReport r) =>
        new(project, projectName, r.Card, r.Title, OutcomeOf(r), r.Date, r.Id);

    public static SinceAnswer Build(DateTime since, DateTime now, IEnumerable<SinceLanded> landed, IEnumerable<SinceStuck> stuck, IEnumerable<NeedsYouItem> waiting)
    {
        var l = landed.OrderByDescending(x => x.At, StringComparer.Ordinal).ToList();
        var s = stuck.ToList();
        var w = NeedsYouItem.Order(waiting);
        return new SinceAnswer(since, now, l, s, w, NextOf(l, s, w));
    }

    public static string NextOf(IReadOnlyList<SinceLanded> landed, IReadOnlyList<SinceStuck> stuck, IReadOnlyList<NeedsYouItem> waiting)
    {
        if (waiting.FirstOrDefault(x => x.Kind != NeedKind.Decision) is { } ask)
            return $"Answer {ask.AgentName ?? "the agent"} in {ask.ProjectName}: it's waiting ({ask.Title}).";
        if (waiting.FirstOrDefault() is { } d)
            return $"Decide {d.Card}{(d.CardTitle is { Length: > 0 } t ? $" ({t})" : "")} in {d.ProjectName}: {d.Title}";
        if (stuck.FirstOrDefault() is { } st) return $"Look at {st.Name} in {st.ProjectName}: {st.Why}.";
        if (landed.FirstOrDefault() is { } first) return $"Read the report for {first.Card} in {first.ProjectName}, the newest thing to land.";
        return "Nothing is waiting on you: pick the next card to work.";
    }

    public static string TextOf(SinceAnswer a)
    {
        var sb = new StringBuilder();
        sb.Append("Since ").Append(Stamp(a.Since)).Append(": ")
          .Append(a.Landed.Count).Append(" landed, ").Append(a.Stuck.Count).Append(" stuck, ").Append(a.Waiting.Count).Append(" waiting on you.\n");
        foreach (var l in a.Landed.Take(MostShown))
            sb.Append("Landed: ").Append(l.Card).Append(' ').Append(l.Title).Append(l.Outcome.Length > 0 ? " — " + l.Outcome : "").Append('\n');
        foreach (var s in a.Stuck.Take(MostShown)) sb.Append("Stuck: ").Append(s.Name).Append(" (").Append(s.ProjectName).Append("): ").Append(s.Why).Append('\n');
        foreach (var w in a.Waiting.Take(MostShown))
        {
            sb.Append("Needs you: ").Append(w.ProjectName).Append(": ").Append(w.Title);
            var options = w.Questions.FirstOrDefault()?.Options;
            if (options is { Count: > 0 }) sb.Append(" [").Append(string.Join(" / ", options.Select(o => o.Label))).Append(']');
            sb.Append('\n');
        }
        sb.Append("Next: ").Append(a.Next);
        return sb.ToString();
    }
}
