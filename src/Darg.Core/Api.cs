using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public sealed class ApiError(string message) : Exception(message);

public sealed record ApiCommand(string Name, string Usage, Func<ApiArgs, Task<string>> Run);

public sealed class ApiArgs
{
    readonly JsonObject _o;
    public ApiArgs(JsonObject o) => _o = o;

    public static ApiArgs Parse(string body, IEnumerable<KeyValuePair<string, string>>? query = null)
    {
        JsonObject o;
        var t = body.Trim();
        if (t.Length == 0) o = [];
        else
        {
            try { o = JsonNode.Parse(t) as JsonObject ?? new JsonObject { ["text"] = t }; }
            catch (JsonException) { o = new JsonObject { ["text"] = t }; }
        }
        foreach (var (k, v) in query ?? []) o[k] ??= v;
        return new ApiArgs(o);
    }

    public string? Get(string name)
    {
        var n = _o[name];
        if (n is null) return null;
        var s = n is JsonValue v && v.TryGetValue<string>(out var str) ? str : n.ToJsonString();
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    public string Need(string name) => Get(name) ?? throw new ApiError($"Missing \"{name}\".");

    public IReadOnlyList<string> List(string name) => _o[name] switch
    {
        JsonArray a => a.Select(x => x?.ToString().Trim() ?? "").Where(x => x.Length > 0).ToList(),
        null => [],
        _ => (Get(name) ?? "").Split([' ', ',', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList(),
    };
}

public sealed class DargApi
{
    readonly Dictionary<string, ApiCommand> _commands = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ApiCommand> Commands => _commands.Values;

    public void Add(string name, string usage, Func<ApiArgs, Task<string>> run) => _commands[name] = new ApiCommand(name, usage, run);
    public void Add(string name, string usage, Func<ApiArgs, string> run) => Add(name, usage, a => Task.FromResult(run(a)));

    public void Clear() => _commands.Clear();

    public string Help()
    {
        var sb = new StringBuilder();
        foreach (var c in _commands.Values.OrderBy(c => c.Name, StringComparer.Ordinal)) sb.AppendLine(CultureInfo.InvariantCulture, $"{c.Name}: {c.Usage}");
        return sb.ToString();
    }

    public async Task<(int Status, string Body)> Call(string name, ApiArgs args)
    {
        if (!_commands.TryGetValue(name, out var c)) return (404, $"No command \"{name}\". These are:\n{Help()}");
        using var _ = TimingLedger.Shared.Time("api " + c.Name);
        try { return (200, await c.Run(args)); }
        catch (ApiError e) { return (400, e.Message); }
    }

    public static string Json(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
}
