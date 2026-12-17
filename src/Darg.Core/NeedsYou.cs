using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public enum NeedKind { Question, Permission, Decision }

public sealed record NeedOption(string Label, string Description, bool Recommended = false, string Action = "");

public sealed record NeedQuestion(string Header, string Question, bool MultiSelect, IReadOnlyList<NeedOption> Options);

public sealed record NeedsYouItem(
    NeedKind Kind, string Project, string ProjectName, string Title,
    string Detail = "", string? Agent = null, string? AgentName = null, int At = -1,
    string? Card = null, string? CardTitle = null, string AskedBy = "", bool NoDecision = false,
    IReadOnlyList<NeedQuestion>? Questions = null, RunningOnMark? RunningOn = null)
{
    public IReadOnlyList<NeedQuestion> Questions { get; init; } = Questions ?? [];

    public string Key => Kind == NeedKind.Decision ? $"decision:{Project}:{Card}" : $"{Kind.ToString().ToLowerInvariant()}:{Agent}:{At}";

    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind.ToString().ToLowerInvariant(), ["key"] = Key, ["project"] = Project, ["projectName"] = ProjectName,
        ["title"] = Title, ["detail"] = Detail, ["agent"] = Agent, ["agentName"] = AgentName, ["at"] = At < 0 ? null : At,
        ["card"] = Card, ["cardTitle"] = CardTitle, ["askedBy"] = AskedBy, ["noDecision"] = NoDecision,
        ["runningOn"] = RunningOn?.ToJson(),
        ["questions"] = new JsonArray(Questions.Select(q => (JsonNode?)new JsonObject
        {
            ["header"] = q.Header, ["question"] = q.Question, ["multiSelect"] = q.MultiSelect,
            ["options"] = new JsonArray(q.Options.Select(o => (JsonNode?)new JsonObject
            {
                ["label"] = o.Label, ["description"] = o.Description, ["recommended"] = o.Recommended, ["action"] = o.Action,
            }).ToArray()),
        }).ToArray()),
    };

    public static NeedsYouItem? From(JsonObject o)
    {
        if (!Enum.TryParse<NeedKind>(Str(o, "kind"), true, out var kind) || Str(o, "project").Length == 0) return null;
        var questions = (o["questions"] as JsonArray ?? []).OfType<JsonObject>().Select(q => new NeedQuestion(
            Str(q, "header"), Str(q, "question"), Bool(q, "multiSelect"),
            (q["options"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(x => new NeedOption(Str(x, "label"), Str(x, "description"), Bool(x, "recommended"), Str(x, "action")))
                .Where(x => x.Label.Length > 0).ToList())).ToList();
        return new NeedsYouItem(kind, Str(o, "project"), Str(o, "projectName") is { Length: > 0 } n ? n : Str(o, "project"), Str(o, "title"),
            Str(o, "detail"), Opt(o, "agent"), Opt(o, "agentName"), o["at"] is JsonValue v && v.TryGetValue<int>(out var at) ? at : -1,
            Opt(o, "card"), Opt(o, "cardTitle"), Str(o, "askedBy"), Bool(o, "noDecision"), questions, RunningOnMark.From(o["runningOn"]));
    }

    public static IReadOnlyList<NeedsYouItem> List(JsonNode? answer) =>
        answer is JsonObject { } wrap && wrap["items"] is JsonArray inner ? List(inner)
        : answer is JsonArray a ? a.OfType<JsonObject>().Select(From).OfType<NeedsYouItem>().ToList() : [];

    public static NeedsYouItem ForDecision(string project, string projectName, Card card, CardDecision decision, bool noDecision) =>
        new(NeedKind.Decision, project, projectName, decision.Question, decision.Context, Card: card.Id, CardTitle: card.Title,
            AskedBy: decision.AskedBy, NoDecision: noDecision,
            Questions: [new NeedQuestion("", decision.Question, false,
                decision.Options.OrderByDescending(o => o.Recommended)
                    .Select(o => new NeedOption(o.Label, o.Description, o.Recommended, o.Action.ToString().ToLowerInvariant())).ToList())]);

    public static IReadOnlyList<NeedsYouItem> Order(IEnumerable<NeedsYouItem> items) =>
        items.Select((x, i) => (x, i)).OrderBy(t => t.x.Kind == NeedKind.Decision ? 1 : 0).ThenBy(t => t.i).Select(t => t.x).ToList();

    static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static string? Opt(JsonObject o, string key) => Str(o, key) is { Length: > 0 } s ? s : null;
    static bool Bool(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
