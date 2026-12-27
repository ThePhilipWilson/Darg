using System.Globalization;
using System.Text.Json.Nodes;

namespace Darg.Core.Remote;

public static class ClaudeDraw
{
        public static int Port(IEnvironment env) => int.TryParse(env.Variable("CLAUDE_DRAW_PORT"), out var p) ? p : 7331;
    public static string Url(IEnvironment env) => $"http://127.0.0.1:{Port(env)}/";

    public sealed record State(int Canvases, bool Asking, int Queued, int Unread, int Sessions, bool Lan, string? Code, string? LanUrl);

    public static async Task<State?> Read(IEnvironment env, IToolNetwork net)
    {
        try
        {
            var s = JsonNode.Parse((await net.Get(Url(env) + "state")).Body);
            if (s is null || (bool?)s["ok"] != true) return null;
            return new State(
                (int?)s["canvases"] ?? 0,
                s["active"] is JsonObject,
                (int?)s["queued"] ?? 0,
                (s["uncollected"] as JsonArray)?.Count ?? 0,
                (s["sessions"] as JsonArray)?.Count ?? 0,
                (bool?)s["lan"] ?? false,
                (string?)s["code"],
                (string?)s["urls"]?["lan"]?[0]?["url"]);
        }
        catch (Exception) { return null; }
    }

    public static string Describe(State? s)
    {
        if (s is null) return "not running: it starts when an agent first asks for a drawing";
        var parts = new List<string>
        {
            s.Canvases switch { 0 => "no canvas open", 1 => "1 canvas open", var n => $"{n} canvases open" },
        };
        if (s.Asking || s.Queued > 0) parts.Add($"{(s.Asking ? 1 : 0) + s.Queued} waiting to be drawn");
        if (s.Unread > 0) parts.Add($"{s.Unread} sent, not yet read by an agent");
        parts.Add(s.Sessions == 1 ? "1 session" : $"{s.Sessions} sessions");
        if (s.Lan && s.LanUrl is not null) parts.Add($"other devices: {s.LanUrl}" + (s.Code is { Length: 6 } c ? $" (code {c[..3]}-{c[3..]})" : ""));
        return string.Join(" · ", parts);
    }

    public static async Task<string?> Blank(IEnvironment env, IToolNetwork net)
    {
        try
        {
            var r = await net.PostJson(Url(env) + "blank", "{}");
            if (r.Ok) return null;
            var body = JsonNode.Parse(r.Body);
            return (string?)body?["error"] ?? $"the daemon said {r.Status}";
        }
        catch (Exception e) { return e.Message; }
    }

    public static void Open(IShellOpen shell, IEnvironment env) => shell.Open(Url(env));

    public static string? DaemonScript(IEnvironment env, IFileStore files)
    {
        var claude = UserHome.Claude(env);
        var skill = Path.Combine(claude, "skills", "claude-draw", "server", "daemon.js");
        if (files.Exists(skill)) return skill;
        var plugins = Path.Combine(claude, "plugins");
        if (!files.DirectoryExists(plugins)) return null;
        try
        {
            return files.Files(plugins, "daemon.js", recursive: true)
                .Where(f => f.Replace('\\', '/').Contains("claude-draw") && f.Replace('\\', '/').EndsWith("server/daemon.js", StringComparison.Ordinal))
                .OrderByDescending(files.LastWriteTime)
                .FirstOrDefault();
        }
        catch (Exception) { return null; }
    }

    public static bool Start(IProcessStarter starter, IEnvironment env, IFileStore files) =>
        DaemonScript(env, files) is { } script
        && starter.Launch(new ProcessSpec("node", [script, "--port", Port(env).ToString(CultureInfo.InvariantCulture)], Hidden: true, WorkingFolder: Path.GetDirectoryName(script)));

    public static string AskToDraw(string about) =>
        about.Trim().Length == 0
            ? "I want to draw something for you. Put a blank canvas up for me with request_drawing (a short prompt such as \"Draw what you want to show me\"), wait for it with collect_drawing, then read what I send and carry on from it."
            : $"I want to draw something for you about this: {about.Trim()}\n\nPut a canvas up for me with request_drawing: if it is about something on screen or an image you can capture or already have, pass it as image_path so I can mark it up; otherwise a blank canvas. Make the prompt say what to draw. Wait for it with collect_drawing, then read what I send and carry on from it.";
}
