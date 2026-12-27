using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Projects;

public sealed class ProjectCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string? Cwd { get; set; }
    public string? Os { get; set; }
}

public sealed class ProjectPreview
{
    public string? Command { get; set; }
    public string? Cwd { get; set; }
    public string? Url { get; set; }
}

public sealed class ProjectRepo
{
    public string Folder { get; set; } = "";
    public string? Remote { get; set; }
}

public sealed record ProjectFileRead(ProjectFile? File, string? Error, bool Exists);

public sealed record ProjectFileWrite(bool Wrote, string? Error);

public sealed class ProjectFile
{
    public const string FileName = "project.json";
    public const int CurrentVersion = 1;

    static readonly string[] Known =
        ["version", "id", "name", "color", "commands", "commits", "preview", "github", "features", "favourSonnet", "repos"];

    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public int Version { get; set; } = CurrentVersion;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Color { get; set; }
    public List<ProjectCommand> Commands { get; set; } = [];
    public Dictionary<string, string> Commits { get; set; } = [];
    public ProjectPreview? Preview { get; set; }
    public string? GitHub { get; set; }
    public List<string> Features { get; set; } = [];
    public bool FavourSonnet { get; set; }
    public List<ProjectRepo> Repos { get; set; } = [];
    public JsonObject Extra { get; set; } = new();

    public static string PathIn(string dargFolder) => Path.Combine(dargFolder, FileName);

    public static ProjectFileRead Read(string path, IFileStore? store = null)
    {
        var files = store ?? Adapters.InstanceSeams.Files;
        if (!files.Exists(path)) return new(null, null, false);
        try { return FromText(files.ReadAllText(path), Path.GetFileName(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(null, $"{Path.GetFileName(path)} can't be read: {e.Message}", true);
        }
    }

    public static ProjectFileRead FromText(string? text, string name = FileName)
    {
        if (text is null) return new(null, null, false);
        try { return new(FromNode(Parse(text)), null, true); }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            return new(null, $"{name} can't be read: {e.Message}", true);
        }
    }

    static readonly ConcurrentDictionary<string, string> Written = new(StringComparer.OrdinalIgnoreCase);

    static string Key(string path) { try { return Path.GetFullPath(path); } catch (Exception) { return path; } }

    public static bool TakeWritten(string path, string? text) =>
        Written.TryRemove(Key(path), out var mine) && text is not null && mine == text;

    public ProjectFileWrite Write(string path, IFileStore? store = null)
    {
        var files = store ?? Adapters.InstanceSeams.Files;
        JsonObject? disk = null;
        if (files.Exists(path))
        {
            try { disk = Parse(files.ReadAllText(path)); }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
            { return new(false, $"{Path.GetFileName(path)} can't be read, so it was left as it was: {e.Message}"); }
        }
        var node = ToNode(disk);
        if (disk is not null && JsonNode.DeepEquals(disk, node)) return new(false, null);

        try
        {
            files.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                var text = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
                files.WriteAllText(temp, text);
                Written[Key(path)] = text;
                files.Move(temp, path, overwrite: true);
            }
            finally { if (files.Exists(temp)) files.Delete(temp); }
            return new(true, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(false, $"{Path.GetFileName(path)} couldn't be written: {e.Message}");
        }
    }

    static JsonObject Parse(string text) =>
        JsonNode.Parse(text, null, Lenient) as JsonObject ?? throw new InvalidDataException("the top level isn't an object");

    static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static ProjectFile FromNode(JsonObject o)
    {
        var f = new ProjectFile
        {
            Version = o["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : CurrentVersion,
            Id = Str(o, "id") ?? "", Name = Str(o, "name") ?? "", Color = Str(o, "color"), GitHub = Str(o, "github"),
        };
        if (o["commands"] is JsonArray cmds)
            foreach (var c in cmds.OfType<JsonObject>())
                f.Commands.Add(new() { Name = Str(c, "name") ?? "", Command = Str(c, "command") ?? "", Cwd = Str(c, "cwd"), Os = Str(c, "os") });
        if (o["commits"] is JsonObject rules)
            foreach (var (k, val) in rules)
                if (val is JsonValue rv && rv.TryGetValue<string>(out var rule)) f.Commits[k] = rule;
        if (o["preview"] is JsonObject p)
            f.Preview = new() { Command = Str(p, "command"), Cwd = Str(p, "cwd"), Url = Str(p, "url") };
        if (o["features"] is JsonArray feats)
            f.Features = feats.Select(x => x is JsonValue fv && fv.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
        if (o["favourSonnet"] is JsonValue fs && fs.TryGetValue<bool>(out var favour)) f.FavourSonnet = favour;
        if (o["repos"] is JsonArray repos)
            foreach (var r in repos.OfType<JsonObject>())
                f.Repos.Add(new() { Folder = Str(r, "folder") ?? "", Remote = Str(r, "remote") });
        foreach (var (k, val) in o)
            if (!Known.Contains(k)) f.Extra[k] = val?.DeepClone();
        return f;
    }

    JsonObject ToNode(JsonObject? disk)
    {
        var o = new JsonObject { ["version"] = Version, ["id"] = Id, ["name"] = Name };
        if (Color is not null) o["color"] = Color;
        if (GitHub is not null) o["github"] = GitHub;
        o["commands"] = new JsonArray(Commands.Select(c =>
        {
            var j = new JsonObject { ["name"] = c.Name, ["command"] = c.Command };
            if (c.Cwd is not null) j["cwd"] = c.Cwd;
            if (c.Os is not null) j["os"] = c.Os;
            return (JsonNode)j;
        }).ToArray());
        o["commits"] = new JsonObject(Commits.Select(k => KeyValuePair.Create(k.Key, (JsonNode?)k.Value)));
        if (Preview is not null)
        {
            var p = new JsonObject();
            if (Preview.Command is not null) p["command"] = Preview.Command;
            if (Preview.Cwd is not null) p["cwd"] = Preview.Cwd;
            if (Preview.Url is not null) p["url"] = Preview.Url;
            o["preview"] = p;
        }
        o["features"] = new JsonArray(Features.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
        if (FavourSonnet) o["favourSonnet"] = true;
        o["repos"] = new JsonArray(Repos.Select(r =>
        {
            var j = new JsonObject { ["folder"] = r.Folder };
            if (r.Remote is not null) j["remote"] = r.Remote;
            return (JsonNode)j;
        }).ToArray());
        foreach (var source in new[] { Extra, disk })
            if (source is not null)
                foreach (var (k, val) in source)
                    if (!Known.Contains(k)) o[k] = val?.DeepClone();
        return o;
    }
}

public sealed record ProjectFileChange(ProjectConfig Config, IReadOnlyList<string> Changed, string? Error)
{
    public string What => Changed.Count switch
    {
        0 => "nothing Darg uses",
        1 => Changed[0],
        _ => string.Join(", ", Changed.Take(Changed.Count - 1)) + " and " + Changed[^1],
    };
}

public static class ProjectFileWatch
{
    static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name", ["color"] = "colour", ["commands"] = "commands", ["commits"] = "commit rules",
        ["preview"] = "preview", ["gitHub"] = "GitHub account", ["features"] = "features", ["favourSonnet"] = "favour Sonnet",
    };

    public static ProjectFileChange? Changed(ProjectConfig current, string? seen, string? now)
    {
        if (now is null || now == seen) return null;
        var read = ProjectFile.FromText(now);
        if (read.Error is not null) return new(Copy(current), [], read.Error);
        var after = Copy(current);
        if (read.File is not { } file || !ProjectData.TakeFrom(after, file)) return null;
        var before = Copy(current);
        if (ProjectFile.FromText(seen).File is { } was) ProjectData.TakeFrom(before, was);
        var changed = Differ(before, after);
        return changed.Count == 0 ? null : new(after, changed, null);
    }

    public static List<string> Differ(ProjectConfig a, ProjectConfig b) =>
        SharedSettings.Changed(a, b).Select(k => Labels.GetValueOrDefault(k, k)).ToList();

    public static ProjectConfig Copy(ProjectConfig p) => JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(p))!;
}
