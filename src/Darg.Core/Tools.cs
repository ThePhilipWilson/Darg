using System.Text.Json.Nodes;
using Darg.Core.Platform;
using Darg.Core.Projects.Adapters;

namespace Darg.Core.Projects;

public sealed class ToolConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "web";
    public string Url { get; set; } = "";
    public string? Start { get; set; }

    public static List<ToolConfig> Defaults(IEnvironment env, IFileStore files)
    {
        var local = env.LocalAppDataFolder;
        var ollamaApp = Path.Combine(local, "Programs", "Ollama", "ollama app.exe");
        return
        [
            new() { Id = "forge", Name = "Forge", Kind = "forge", Url = "http://127.0.0.1:7860" },
            new() { Id = "comfyui", Name = "ComfyUI", Kind = "comfyui", Url = "http://127.0.0.1:8188" },
            new() { Id = "ollama", Name = "Ollama", Kind = "ollama", Url = "http://127.0.0.1:11434", Start = files.Exists(ollamaApp) ? ollamaApp : null },
            new() { Id = "pinokio", Name = "Pinokio", Kind = "pinokio", Url = "http://127.0.0.1:42000" },
        ];
    }
}

public sealed record ToolStatus(bool Up, string Detail);

public static class Tools
{
    static async Task<JsonNode?> Get(string url, IToolNetwork net)
    {
        try { return await net.Get(url) is { Ok: true } r ? JsonNode.Parse(r.Body) : null; }
        catch (Exception) { return null; }
    }
    public static async Task<ToolStatus> Check(ToolConfig t, IToolNetwork? net = null)
    {
        net ??= ToolSeams.Network;
        var u = t.Url.TrimEnd('/');
        switch (t.Kind)
        {
            case "forge":
                var opts = await Get($"{u}/sdapi/v1/options", net);
                return opts is null ? new(false, "not running") : new(true, $"model: {Short((string?)opts["sd_model_checkpoint"])}");
            case "comfyui":
                var stats = await Get($"{u}/system_stats", net);
                var queue = stats is null ? null : await Get($"{u}/queue", net);
                return stats is null ? new(false, "not running")
                    : new(true, $"{(string?)stats["devices"]?[0]?["name"] ?? "running"} · queue {(queue?["queue_running"] as JsonArray)?.Count ?? 0} running, {(queue?["queue_pending"] as JsonArray)?.Count ?? 0} waiting");
            case "ollama":
                var tags = await Get($"{u}/api/tags", net);
                var chat = (tags?["models"] as JsonArray ?? []).Count(m => !IsEmbedding((string?)m?["name"] ?? "", (string?)m?["details"]?["family"] ?? ""));
                return tags is null ? new(false, "not running") : new(true, $"{chat} models to talk to");
            default:
                try { var r = await net.Get(u); return new(true, $"answering ({r.Status})"); }
                catch (Exception) { return new(false, "not running"); }
        }
    }

    static string Short(string? model) => model is null ? "?" : Path.GetFileNameWithoutExtension(model.Split(' ')[0]);

    public static async Task<List<string>> ForgeModels(string url, IToolNetwork? net = null) =>
        (await Get($"{url.TrimEnd('/')}/sdapi/v1/sd-models", net ?? ToolSeams.Network) as JsonArray ?? []).Select(m => (string?)m?["title"]).OfType<string>().ToList();

    public static async Task<(byte[]? Png, string Error)> ForgeTxt2Img(string url, string prompt, string negative, int width, int height, int steps, long seed = -1, IToolNetwork? net = null)
    {
        try
        {
            var body = new JsonObject
            {
                ["prompt"] = prompt, ["negative_prompt"] = negative, ["width"] = width, ["height"] = height,
                ["steps"] = steps, ["seed"] = seed, ["cfg_scale"] = 6, ["sampler_name"] = "Euler a",
            };
            var r = await (net ?? ToolSeams.Network).PostJson($"{url.TrimEnd('/')}/sdapi/v1/txt2img", body.ToJsonString());
            var json = JsonNode.Parse(r.Body);
            if (!r.Ok) return (null, (string?)json?["detail"] ?? (string?)json?["error"] ?? $"HTTP {r.Status}");
            var b64 = (string?)json?["images"]?[0];
            return b64 is null ? (null, "Forge sent no image.") : (Convert.FromBase64String(b64), "");
        }
        catch (Exception e) { return (null, e.Message); }
    }

    public static async Task<List<string>> OllamaModels(string url, IToolNetwork? net = null) =>
        ((await Get($"{url.TrimEnd('/')}/api/tags", net ?? ToolSeams.Network))?["models"] as JsonArray ?? [])
            .Where(m => !IsEmbedding((string?)m?["name"] ?? "", (string?)m?["details"]?["family"] ?? ""))
            .Select(m => (string?)m?["name"]).OfType<string>().ToList();

    public static bool IsEmbedding(string name, string family) =>
        name.Contains("embed", StringComparison.OrdinalIgnoreCase) || family.Contains("bert", StringComparison.OrdinalIgnoreCase);

    public static async Task<(string Text, string Error)> OllamaAsk(string url, string model, string prompt, IToolNetwork? net = null)
    {
        try
        {
            var r = await (net ?? ToolSeams.Network).PostJson($"{url.TrimEnd('/')}/api/generate", new JsonObject { ["model"] = model, ["prompt"] = prompt, ["stream"] = false }.ToJsonString());
            var json = JsonNode.Parse(r.Body);
            if (r.Ok) return ((string?)json?["response"] ?? "", "");
            var said = (string?)json?["error"] ?? $"HTTP {r.Status}";
            return ("", said.Contains("memory", StringComparison.OrdinalIgnoreCase) || said.Contains("alloc", StringComparison.OrdinalIgnoreCase)
                ? $"{said}. The GPU is probably full (Forge or ComfyUI holds a model): try a smaller model, or free the GPU first." : said);
        }
        catch (Exception e) { return ("", e.Message); }
    }

    public static async Task<List<string>> ComfyRecent(string url, int count = 8, IToolNetwork? net = null)
    {
        var u = url.TrimEnd('/');
        var history = await Get($"{u}/history?max_items={count}", net ?? ToolSeams.Network) as JsonObject;
        var urls = new List<string>();
        foreach (var (_, run) in history?.Reverse() ?? [])
            foreach (var (_, output) in run?["outputs"] as JsonObject ?? [])
                foreach (var img in output?["images"] as JsonArray ?? [])
                    urls.Add($"{u}/view?filename={Uri.EscapeDataString((string?)img?["filename"] ?? "")}&subfolder={Uri.EscapeDataString((string?)img?["subfolder"] ?? "")}&type={(string?)img?["type"] ?? "output"}");
        return urls.Take(count).ToList();
    }

    public static async Task<byte[]?> Fetch(string url, IToolNetwork? net = null)
    {
        try { return await (net ?? ToolSeams.Network).GetBytes(url); } catch (Exception) { return null; }
    }

    public static bool Launch(IProcessStarter starter, string program) =>
        OperatingSystem.IsWindows() ? starter.Launch(new ProcessSpec("explorer.exe", [program]))
        : OperatingSystem.IsMacOS() ? starter.Launch(new ProcessSpec("open", [program]))
        : starter.Launch(new ProcessSpec(program));
}
