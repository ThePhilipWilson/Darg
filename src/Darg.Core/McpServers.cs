using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public sealed class McpChoice
{
    public Dictionary<string, JsonObject> On { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Off { get; set; } = [];
}

public sealed record McpServer(string Name, string Source, JsonObject Definition, bool DefaultOn = false, string? Why = null)
{
    public string Runs => (string?)Definition["url"] is { Length: > 0 } url ? url
        : string.Join(' ', new[] { (string?)Definition["command"] ?? "" }.Concat((Definition["args"] as JsonArray ?? []).Select(a => a?.ToString() ?? ""))).Trim();
}

public static class McpServers
{
    public const string ClaudeDraw = "claude-draw";

    public const string DargServer = "darg";

    public static JsonObject DargDefinition(string url) => new() { ["type"] = "http", ["url"] = url };

    public sealed record Sources(string ClaudeDir, string ClaudeJson, IFileStore Files, TimeProvider? Clock = null, string? DargUrl = null)
    {
        public static Sources Here(IEnvironment env, IFileStore files, TimeProvider? clock = null, string? dargUrl = null) => env.Variable("CLAUDE_CONFIG_DIR") is { Length: > 0 } d
            ? new(d, Path.Combine(d, ".claude.json"), files, clock, dargUrl)
            : new(UserHome.Claude(env), Path.Combine(UserHome.Folder(env), ".claude.json"), files, clock, dargUrl);

        internal DateTime Now => (Clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    }

    public static bool IsUnityProject(ProjectConfig project, IFileStore files)
    {
        try { return project.ExistingRepos(files).Any(r => FolderHere(files, Path.Combine(r, "ProjectSettings"))); }
        catch (Exception) { return false; }
    }

    static readonly Regex UnityWords = new(@"unity|coplay", RegexOptions.IgnoreCase);

    public static bool IsUnityServer(string name, JsonObject definition) =>
        UnityWords.IsMatch(name) || UnityWords.IsMatch((string?)definition["command"] ?? "") || UnityWords.IsMatch((string?)definition["url"] ?? "")
        || (definition["args"] as JsonArray ?? []).Any(a => UnityWords.IsMatch(a?.ToString() ?? ""));

    public static List<McpServer> Offered(ProjectConfig project, Sources from)
    {
        var list = new List<McpServer>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unity = IsUnityProject(project, from.Files);
        void Add(string name, string source, JsonObject def, bool defaultOn, string? why)
        {
            if (name.Trim().Length == 0 || !seen.Add(name)) return;
            if (!defaultOn && unity && IsUnityServer(name, def)) (defaultOn, why) = (true, "a Unity server, in a Unity project");
            list.Add(new McpServer(name, source, def, defaultOn, why));
        }
        var repos = SafeRepos(project, from.Files);
        var claudeJson = ReadObject(from, from.ClaudeJson);

        if (claudeJson?["projects"] is JsonObject projects)
            foreach (var (path, entry) in projects)
                if (repos.Any(r => SamePath(r, path)))
                    foreach (var (name, def) in Servers(entry?["mcpServers"]))
                        Add(name, $"this machine, for {ProjectConfig.RepoName(path)}", def, true, "set up for this project's folder");
        foreach (var r in repos)
            foreach (var (name, def) in Servers(ReadObject(from, Path.Combine(r, ".mcp.json"))?["mcpServers"]))
                Add(name, $"{ProjectConfig.RepoName(r)}/.mcp.json", def, true, "the project's .mcp.json");
        foreach (var (name, def) in Servers(claudeJson?["mcpServers"]))
            Add(name, "~/.claude.json", def, false, null);
        foreach (var (plugin, name, def) in PluginServers(from, repos, from.ClaudeDir))
            Add(name, $"plugin {plugin}", def, name.Equals(ClaudeDraw, StringComparison.OrdinalIgnoreCase),
                name.Equals(ClaudeDraw, StringComparison.OrdinalIgnoreCase) ? "Darg's ✎ Draw uses it" : null);
        return list;
    }

    public sealed record Row(McpServer Server, bool On, bool Kept);

    public static List<Row> Rows(ProjectConfig project, Sources from)
    {
        var offered = Offered(project, from);
        var rows = offered.Select(s => new Row(s, Ticked(s, project.Mcp), false)).ToList();
        foreach (var (name, def) in project.Mcp?.On ?? [])
            if (!offered.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                rows.Add(new Row(new McpServer(name, "kept by Darg", def), true, true));
        return rows;
    }

    public static bool Ticked(McpServer server, McpChoice? choice) =>
        !(choice?.Off.Contains(server.Name, StringComparer.OrdinalIgnoreCase) ?? false)
        && (server.DefaultOn || (choice?.On.ContainsKey(server.Name) ?? false));

    public static void Tick(ProjectConfig project, McpServer server, bool on)
    {
        var c = project.Mcp ??= new McpChoice();
        c.Off.RemoveAll(n => n.Equals(server.Name, StringComparison.OrdinalIgnoreCase));
        c.On.Remove(server.Name);
        if (on) c.On[server.Name] = (JsonObject)server.Definition.DeepClone();
        else if (server.DefaultOn) c.Off.Add(server.Name);
    }

    public static Dictionary<string, JsonObject> Chosen(ProjectConfig project, Sources from)
    {
        var chosen = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows(project, from))
            if (row.On) chosen[row.Server.Name] = row.Server.Definition;
        return chosen;
    }

    public static string ConfigText(IReadOnlyDictionary<string, JsonObject> servers)
    {
        var all = new JsonObject();
        foreach (var (name, def) in servers) all[name] = def.DeepClone();
        return new JsonObject { ["mcpServers"] = all }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "mcp", FileNames.Safe(projectId.Length > 0 ? projectId : "default") + ".json");

    public static List<string> LaunchArgs(ProjectConfig? project, string instanceFolder, Sources from)
    {
        List<string> args = ["--strict-mcp-config"];
        if (project is null)
        {
            if (from.DargUrl is not { Length: > 0 } onlyDarg) return args;
            try
            {
                var own = FileFor("", instanceFolder);
                WriteIfChanged(from, own, ConfigText(new Dictionary<string, JsonObject> { [DargServer] = DargDefinition(onlyDarg) }));
                args.AddRange(["--mcp-config", own]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return args;
        }
        try
        {
            var file = FileFor(project.Id, instanceFolder);
            var text = KeptText(project, file, from);
            if (text is null) return args;
            WriteIfChanged(from, file, text);
            args.AddRange(["--mcp-config", file]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return args;
    }


    sealed record Stamp(string Path, bool Folder, bool Exists, long Length, long Ticks)
    {
        public static Stamp Of(IFileStore files, string path, bool folder)
        {
            try
            {
                if (folder) return files.DirectoryExists(path) ? new(path, true, true, 0, files.LastWriteUtc(path).Ticks) : new(path, true, false, 0, 0);
                if (!files.Exists(path)) return new(path, false, false, 0, 0);
                var (length, ticks) = files.Stamp(path);
                return new(path, false, true, length, ticks);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return new(path, folder, false, -1, 0);
            }
        }

        public bool IsCurrent(IFileStore files) => Of(files, Path, Folder) == this;

        public bool SettledBy(DateTime lookedAt) => !Exists || Ticks < (lookedAt - Racy).Ticks;
    }

    static readonly TimeSpan Racy = TimeSpan.FromSeconds(2);

    sealed record Kept(string Key, List<Stamp> Stamps, string? Text);

    static readonly object Gate = new();
    static readonly Dictionary<string, Kept> Answers = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, (string Text, Stamp Stamp)> Written = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, (Stamp Stamp, string Text)> Texts = new(StringComparer.OrdinalIgnoreCase);
    const long KeepTextUnder = 256 * 1024;

    [ThreadStatic] static List<Stamp>? _looked;

    public static event Action<string>? Reading;

    public static event Action<string>? Writing;

    static Stamp Look(IFileStore files, string path, bool folder)
    {
        var s = Stamp.Of(files, path, folder);
        _looked?.Add(s);
        return s;
    }

    static bool FileHere(IFileStore files, string path) => Look(files, path, false).Exists;
    static bool FolderHere(IFileStore files, string path) => Look(files, path, true).Exists;

    static string? KeptText(ProjectConfig project, string file, Sources from)
    {
        var repos = SafeRepos(project, from.Files);
        var key = string.Join('\n', project.Id, from.ClaudeDir, from.ClaudeJson, from.DargUrl, string.Join('|', repos),
            JsonSerializer.Serialize(project.Mcp));
        Kept? kept;
        lock (Gate) Answers.TryGetValue(file, out kept);
        if (kept is not null && kept.Key == key && kept.Stamps.All(s => s.IsCurrent(from.Files))) return kept.Text;

        var outer = _looked;
        _looked = [];
        try
        {
            var lookedAt = from.Now;
            var chosen = Chosen(project, from);
            if (from.DargUrl is { Length: > 0 } dargUrl) chosen[DargServer] = DargDefinition(dargUrl);
            var text = chosen.Count == 0 ? null : ConfigText(chosen);
            lock (Gate)
                if (_looked.All(s => s.SettledBy(lookedAt))) Answers[file] = new Kept(key, _looked, text);
                else Answers.Remove(file);
            return text;
        }
        finally { _looked = outer; }
    }

    static void WriteIfChanged(Sources from, string file, string text)
    {
        (string Text, Stamp Stamp) last;
        bool known;
        lock (Gate) known = Written.TryGetValue(file, out last);
        if (known && last.Text == text && last.Stamp.IsCurrent(from.Files)) return;
        var now = Stamp.Of(from.Files, file, false);
        if (now.Exists && now.Length < KeepTextUnder * 4)
        {
            Reading?.Invoke(file);
            if (from.Files.ReadAllText(file) == text) { lock (Gate) Written[file] = (text, now); return; }
        }
        Writing?.Invoke(file);
        var temp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        from.Files.WriteAllText(temp, text);
        from.Files.Move(temp, file, overwrite: true);
        lock (Gate) Written[file] = (text, Stamp.Of(from.Files, file, false));
    }

    static string ReadText(Sources from, string file, Stamp stamp)
    {
        lock (Gate)
            if (Texts.TryGetValue(file, out var t) && t.Stamp == stamp) return t.Text;
        var readAt = from.Now;
        Reading?.Invoke(file);
        var text = from.Files.ReadAllText(file);
        lock (Gate)
            if (stamp.Length < KeepTextUnder && stamp.SettledBy(readAt)) Texts[file] = (stamp, text);
            else Texts.Remove(file);
        return text;
    }


    static List<string> SafeRepos(ProjectConfig project, IFileStore files)
    {
        try { return project.ExistingRepos(files); } catch (Exception) { return []; }
    }

    static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    static JsonObject? ReadObject(Sources from, string file)
    {
        try
        {
            var stamp = Look(from.Files, file, false);
            if (!stamp.Exists) return null;
            return JsonNode.Parse(ReadText(from, file, stamp), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    static IEnumerable<(string Name, JsonObject Def)> Servers(JsonNode? node)
    {
        if (node is not JsonObject o) yield break;
        foreach (var (name, def) in o)
            if (def is JsonObject d) yield return (name, (JsonObject)d.DeepClone());
    }

    static IEnumerable<(string Plugin, string Server, JsonObject Def)> PluginServers(Sources from, List<string> repos, string dir)
    {
        var enabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void ReadEnabled(string file)
        {
            if (ReadObject(from, file)?["enabledPlugins"] is not JsonObject e) return;
            foreach (var (k, v) in e)
                if (v is JsonValue jv && jv.TryGetValue<bool>(out var b)) enabled[k] = b;
        }
        ReadEnabled(Path.Combine(dir, "settings.json"));
        foreach (var r in repos)
        {
            ReadEnabled(Path.Combine(r, ".claude", "settings.json"));
            ReadEnabled(Path.Combine(r, ".claude", "settings.local.json"));
        }

        var roots = new List<(string Key, string Root)>();
        if (ReadObject(from, Path.Combine(dir, "plugins", "installed_plugins.json"))?["plugins"] is JsonObject installed)
            foreach (var (key, entries) in installed)
            {
                if (!enabled.TryGetValue(key, out var on) || !on) continue;
                foreach (var e in entries as JsonArray ?? [])
                {
                    if ((string?)e?["installPath"] is not { Length: > 0 } root) continue;
                    var scope = (string?)e?["scope"] ?? "user";
                    if (scope != "user" && (string?)e?["projectPath"] is { } pp && !repos.Any(r => SamePath(r, pp) || IsUnder(r, pp))) continue;
                    roots.Add((key, root));
                    break;
                }
            }
        var skills = Path.Combine(dir, "skills");
        try
        {
            if (FolderHere(from.Files, skills))
                foreach (var d in from.Files.Folders(skills))
                    if (FileHere(from.Files, Path.Combine(d, ".claude-plugin", "plugin.json")))
                    {
                        var name = (string?)ReadObject(from, Path.Combine(d, ".claude-plugin", "plugin.json"))?["name"] ?? Path.GetFileName(d);
                        var key = $"{name}@skills-dir";
                        if (enabled.TryGetValue(key, out var on) && !on) continue;
                        roots.Add((key, d));
                    }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        foreach (var (key, root) in roots)
        {
            var at = key.IndexOf('@');
            var plugin = at > 0 ? key[..at] : key;
            var data = Path.Combine(dir, "plugins", "data", key.Replace('@', '-'));
            var manifest = ReadObject(from, Path.Combine(root, ".claude-plugin", "plugin.json"));
            var found = new List<(string, JsonObject)>();
            switch (manifest?["mcpServers"])
            {
                case JsonObject inline: found.AddRange(ServersIn(inline)); break;
                case JsonValue v when v.TryGetValue<string>(out var rel): found.AddRange(ServersIn(ReadObject(from, Path.Combine(root, rel)))); break;
            }
            if (found.Count == 0) found.AddRange(ServersIn(ReadObject(from, Path.Combine(root, ".mcp.json"))));
            foreach (var (name, def) in found)
                yield return (plugin, name, (JsonObject)Fill(def, root, data));
        }
    }

    static bool IsUnder(string folder, string parent)
    {
        try { return Path.GetFullPath(folder).StartsWith(Path.GetFullPath(parent).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    static IEnumerable<(string, JsonObject)> ServersIn(JsonObject? file) =>
        file is null ? [] : Servers(file["mcpServers"] is JsonObject o ? o : file);

    static JsonNode Fill(JsonNode node, string root, string data) => node switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, kv.Value is null ? null : Fill(kv.Value, root, data)))),
        JsonArray a => new JsonArray(a.Select(x => x is null ? null : Fill(x, root, data)).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(s
            .Replace("${CLAUDE_PLUGIN_ROOT}", root.Replace('\\', '/'))
            .Replace("${CLAUDE_PLUGIN_DATA}", data.Replace('\\', '/'))),
        _ => node.DeepClone(),
    };
}
