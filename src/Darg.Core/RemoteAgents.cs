using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public delegate Task<JsonNode?> ApiCall(string command, object args);

public sealed record RemoteAgent(string Project, string ProjectId, string Id, string Name, string Status, string Doing, bool Open, string? Card, string? Flow)
{
    public bool NeedsYou => Status == "needsyou";
    public bool Working => Status is "working" or "starting";

    public string StateText => Status switch
    {
        "needsyou" => "Needs you",
        "working" => "Working",
        "starting" => "Starting",
        "idle" => "Done",
        "exited" => "Ended",
        "saved" => "Saved",
        _ => Status,
    };

    public int Rank => Status switch { "needsyou" => 0, "working" or "starting" => 1, "idle" => 2, "exited" => 3, _ => 4 };

    public static RemoteAgent From(JsonObject o) => new(
        Str(o["project"]) ?? "", Str(o["projectId"]) ?? "", Str(o["id"]) ?? "", Str(o["name"]) ?? "", Str(o["state"]) ?? "",
        Str(o["doing"]) ?? "", Bool(o["open"]), Str(o["card"]), Str(o["flow"]));

    public static IReadOnlyList<RemoteAgent> List(JsonNode? answer) =>
        answer is JsonArray a ? a.OfType<JsonObject>().Select(From).Select((x, i) => (x, i)).OrderBy(t => t.x.Rank).ThenBy(t => t.i).Select(t => t.x).ToList() : [];

    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    internal static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}

public sealed record TranscriptEntry(int Index, string Kind, string Text, string? Tool = null, string? Result = null, bool Done = true,
    bool Error = false, bool Pending = false, string? Removed = null, string? Added = null, string? Preview = null)
{
    public const int FoldLines = 12;

    public bool Settled => Kind switch { "tool" or "agent" => Done, "permission" or "question" => !Pending, _ => true };

    public string StepLine => Kind == "tool" ? $"{(!Done ? "…" : Error ? "✗" : "✓")} {Tool}: {Text}" : Text;

    public bool HasDetail => Result is not null || Removed is not null || Added is not null || Preview is not null;

    public const int FoldChars = 1200;

    public static (string Shown, int Hidden) FoldText(string text, int lines = FoldLines)
    {
        var all = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var keep = new List<string>();
        var chars = 0;
        foreach (var line in all)
        {
            if (keep.Count == lines || (keep.Count > 0 && chars + line.Length > FoldChars)) break;
            keep.Add(line);
            chars += line.Length + 1;
        }
        var hidden = all.Length - keep.Count;
        if (keep[0].Length > FoldChars)
        {
            var cut = keep[0].LastIndexOf(' ', FoldChars);
            keep[0] = keep[0][..(cut > FoldChars / 2 ? cut : FoldChars)] + " …";
            hidden++;
        }
        return (string.Join("\n", keep), hidden);
    }

    public static TranscriptEntry From(JsonObject o) => new(
        o["i"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1, RemoteAgent.Str(o["kind"]) ?? "", RemoteAgent.Str(o["text"]) ?? "",
        RemoteAgent.Str(o["tool"]), RemoteAgent.Str(o["result"]), o["done"] is null || RemoteAgent.Bool(o["done"]), RemoteAgent.Bool(o["error"]),
        RemoteAgent.Bool(o["pending"]), RemoteAgent.Str(o["removed"]), RemoteAgent.Str(o["added"]), RemoteAgent.Str(o["preview"]));
}

public sealed class AgentFeed(ApiCall call, string id)
{
    readonly List<TranscriptEntry> _entries = [];

    public string Id { get; } = id;
    public string Name { get; private set; } = "";
    public string Project { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string StateText { get; private set; } = "";
    public string Activity { get; private set; } = "";
    public string? Card { get; private set; }
    public bool Working => Status is "working" or "starting";
    public bool NeedsYou => Status == "needsyou";
    public IReadOnlyList<TranscriptEntry> Entries => _entries;

    public async Task<int> Refresh()
    {
        var from = _entries.FindIndex(e => !e.Settled);
        if (from < 0) from = _entries.Count;
        var changedFrom = from;
        var reset = false;
        while (true)
        {
            if (await call("agent", new { id = Id, since = from }) is not JsonObject o) throw new ApiError("The agent didn't come back as an object.");
            Name = RemoteAgent.Str(o["name"]) ?? Name;
            Project = RemoteAgent.Str(o["project"]) ?? Project;
            Status = RemoteAgent.Str(o["status"]) ?? Status;
            StateText = RemoteAgent.Str(o["state"]) ?? StateText;
            Activity = RemoteAgent.Str(o["activity"]) ?? "";
            Card = RemoteAgent.Str(o["card"]);
            var got = (o["items"] as JsonArray ?? []).OfType<JsonObject>().Select(TranscriptEntry.From).ToList();
            var total = o["total"] is JsonValue t && t.TryGetValue<int>(out var tn) ? tn : from + got.Count;
            var next = o["next"] is JsonValue x && x.TryGetValue<int>(out var xn) ? xn : total;
            if (total < from && !reset)
            {
                _entries.Clear();
                from = changedFrom = 0;
                reset = true;
                continue;
            }
            if (from < _entries.Count) _entries.RemoveRange(from, _entries.Count - from);
            _entries.AddRange(got);
            if (got.Count == 0 || next >= total) break;
            from = next;
        }
        return changedFrom;
    }

    public async Task<string> Send(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "";
        return (await call("say", new { id = Id, text, queue = true }))?.ToString() ?? "";
    }
}
