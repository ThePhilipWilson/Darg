using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public sealed class DargMcp(DargApi api)
{
    public const string ToolName = "darg";
    public const string DefaultVersion = "2025-03-26";
    static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    public async Task<JsonNode?> Handle(string body)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(body); }
        catch (System.Text.Json.JsonException) { return Error(null, -32700, "Parse error"); }
        if (msg is not JsonObject o) return Error(null, -32600, "Invalid request");
        var id = o["id"]?.DeepClone();
        var method = (string?)o["method"];
        if (method is null) return null;
        if (id is null) return null;
        switch (method)
        {
            case "initialize":
                var asked = (string?)o["params"]?["protocolVersion"];
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = asked is not null && Versions.Contains(asked) ? asked : DefaultVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "darg", ["version"] = "1" },
                    ["instructions"] = "Call the darg tool with a command from its description and an args object; it is the Darg API.",
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject { ["tools"] = new JsonArray(Tool()) });
            case "tools/call":
                return Result(id, await Call(o["params"] as JsonObject));
            default:
                return Error(id, -32601, $"Method not found: {method}");
        }
    }

    JsonObject Tool() => new()
    {
        ["name"] = ToolName,
        ["description"] = "Run a command of the Darg API (boards, cards, agents, flows, docs, sync). Commands and what each takes:\n" + api.Help(),
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["command"] = new JsonObject { ["type"] = "string", ["description"] = "The command's name, e.g. new-card." },
                ["args"] = new JsonObject { ["type"] = "object", ["description"] = "The command's arguments as an object, e.g. {\"project\": \"x\", \"title\": \"…\"}." },
            },
            ["required"] = new JsonArray("command"),
        },
    };

    async Task<JsonObject> Call(JsonObject? p)
    {
        if ((string?)p?["name"] != ToolName) return Text($"No tool \"{(string?)p?["name"]}\". The tool is \"{ToolName}\".", true);
        var a = p["arguments"] as JsonObject;
        if ((string?)a?["command"] is not { Length: > 0 } command) return Text("Missing \"command\". The tool's description lists them.", true);
        var args = a["args"] switch
        {
            JsonObject obj => obj.DeepClone() as JsonObject ?? [],
            null => [],
            JsonValue v when v.TryGetValue<string>(out var s) => ParseObject(s),
            _ => [],
        };
        try
        {
            var (status, text) = await api.Call(command, new ApiArgs(args));
            return Text(text, status != 200);
        }
        catch (ApiError e) { return Text(e.Message, true); }
    }

    static JsonObject ParseObject(string s)
    {
        try { return JsonNode.Parse(s) as JsonObject ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    static JsonObject Text(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
