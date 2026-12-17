using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public static class PhoneFettle
{
    public static string Context(string project, string? section = null, string? card = null, string? doc = null)
    {
        var line = section is { Length: > 0 } ? $"{project} › {section}" : project;
        if (card is { Length: > 0 }) line += $", card {card} open";
        if (doc is { Length: > 0 }) line += $", doc {doc} open";
        return line + ", on his phone";
    }

    public const string Dictated = "(Dictated on his phone, so read past speech-to-text slips: a misheard word, missing punctuation, \"full stop\" said aloud. If a word matters and you can't tell what he meant, ask with AskUserQuestion.)";

    public static string Message(string context, string text, bool voice)
    {
        var nl = Environment.NewLine;
        return $"[Philip is looking at: {context}]{nl}{nl}" + (voice ? Dictated + nl + nl : "") + text;
    }
}

public sealed record FettleChat(string Id, string Name, string Project, string State, bool Busy, bool NeedsYou, int Count, int From, IReadOnlyList<FettleEntry> Items)
{
    public int NextFrom => Items.FirstOrDefault(i => i.Pending || i.Writing)?.Index ?? Count;
    public FettleEntry? Waiting => Items.LastOrDefault(i => i.Pending);

    public static FettleChat Parse(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        var items = (o["items"] as JsonArray ?? []).Select(i => FettleEntry.Parse(i!.AsObject())).ToList();
        return new FettleChat((string?)o["id"] ?? "", (string?)o["name"] ?? "", (string?)o["project"] ?? "", (string?)o["state"] ?? "",
            (bool?)o["busy"] == true, (bool?)o["needsYou"] == true, (int?)o["count"] ?? items.Count, (int?)o["from"] ?? 0, items);
    }
}

public sealed record FettleEntry(int Index, string Kind, string Text, string? Detail, bool Pending, IReadOnlyList<FettleQuestion> Questions)
{
    public bool Writing { get; init; }

    public static FettleEntry Parse(JsonObject o) => new(
        (int?)o["index"] ?? 0, (string?)o["kind"] ?? "", (string?)o["text"] ?? "", (string?)o["detail"], (bool?)o["pending"] == true,
        (o["questions"] as JsonArray ?? []).Select(q => FettleQuestion.Parse(q!.AsObject())).ToList()) { Writing = (bool?)o["writing"] == true };

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["index"] = Index, ["kind"] = Kind, ["text"] = Text };
        if (Writing) o["writing"] = true;
        if (Detail is not null) o["detail"] = Detail;
        if (Kind is "question" or "permission") o["pending"] = Pending;
        if (Questions.Count > 0) o["questions"] = new JsonArray(Questions.Select(q => (JsonNode)q.ToJson()).ToArray());
        return o;
    }
}

public sealed record FettleQuestion(string Header, string Question, bool MultiSelect, IReadOnlyList<FettleOption> Options, string? Chosen)
{
    public static FettleQuestion Parse(JsonObject o) => new((string?)o["header"] ?? "", (string?)o["question"] ?? "", (bool?)o["multiSelect"] == true,
        (o["options"] as JsonArray ?? []).Select(x => new FettleOption((string?)x?["label"] ?? "", (string?)x?["description"] ?? "")).ToList(), (string?)o["chosen"]);

    public JsonObject ToJson() => new()
    {
        ["header"] = Header, ["question"] = Question, ["multiSelect"] = MultiSelect, ["chosen"] = Chosen,
        ["options"] = new JsonArray(Options.Select(x => (JsonNode)new JsonObject { ["label"] = x.Label, ["description"] = x.Description }).ToArray()),
    };
}

public sealed record FettleOption(string Label, string Description);

public sealed class FettleRemote(Func<string, JsonObject, Task<string>> post)
{
    public async Task<FettleChat> Say(string project, string text, string? chat = null, string? section = null, string? card = null, string? doc = null, bool voice = false)
    {
        var args = new JsonObject { ["project"] = project, ["text"] = text, ["voice"] = voice };
        if (chat is not null) args["chat"] = chat;
        if (section is not null) args["section"] = section;
        if (card is not null) args["card"] = card;
        if (doc is not null) args["doc"] = doc;
        return FettleChat.Parse(await post("fettle-say", args));
    }

    public async Task<FettleChat> Read(string chat, int from = 0) =>
        FettleChat.Parse(await post("fettle", new JsonObject { ["chat"] = chat, ["from"] = from }));

    public async Task<FettleChat> Answer(string chat, IReadOnlyDictionary<string, string> answers)
    {
        var a = new JsonObject();
        foreach (var (q, label) in answers) a[q] = label;
        return FettleChat.Parse(await post("fettle-answer", new JsonObject { ["chat"] = chat, ["answers"] = a }));
    }

    public async Task<FettleChat> Allow(string chat, bool allow) =>
        FettleChat.Parse(await post("fettle-answer", new JsonObject { ["chat"] = chat, ["allow"] = allow }));
}
