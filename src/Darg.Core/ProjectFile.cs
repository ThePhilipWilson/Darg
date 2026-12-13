using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Projects;

/// <summary>A saved command in project.json: <see cref="Os"/> ("windows", "mac") limits it to one OS, none runs everywhere.</summary>
public sealed class ProjectCommand
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>Relative to a repo (PRO-0002 makes it so); kept as written here.</summary>
    public string? Cwd { get; set; }
    public string? Os { get; set; }
}

/// <summary>The dev server, as <see cref="PreviewConfig"/> but with the cwd relative to a repo.</summary>
public sealed class ProjectPreview
{
    public string? Command { get; set; }
    public string? Cwd { get; set; }
    public string? Url { get; set; }
}

/// <summary>A repo in project.json: its folder's name and remote URL, never a path on a machine. The first holds the file.</summary>
public sealed class ProjectRepo
{
    public string Folder { get; set; } = "";
    public string? Remote { get; set; }
}

/// <summary>What reading a project.json found: the file, or why it couldn't be read. A missing file is neither.</summary>
public sealed record ProjectFileRead(ProjectFile? File, string? Error, bool Exists);

/// <summary>What a write did: <see cref="Wrote"/> false with no <see cref="Error"/> means nothing had changed.</summary>
public sealed record ProjectFileWrite(bool Wrote, string? Error);

/// <summary>
/// A project's own settings, shared through the repo: <c>.darg/project.json</c> (PRO-0001; plan
/// <c>docs/design/project-settings-in-the-repo.md</c>). camelCase, comments and trailing commas read as instance.json's do.
/// Keys this Darg doesn't know are kept on a rewrite (<see cref="Extra"/>, and whatever is on disk at the time), so a newer
/// Darg's fields survive an older one. A file that can't be read is reported and never written over; a write goes to a temp
/// file then a rename, and is skipped when the content on disk already says the same.
/// </summary>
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
    /// <summary>Folder (a repo's folder name, "docs" or "boards") to "push", "commit", "ask" or "never".</summary>
    public Dictionary<string, string> Commits { get; set; } = [];
    public ProjectPreview? Preview { get; set; }
    public string? GitHub { get; set; }
    /// <summary>Features the project uses; empty means all, as <see cref="ProjectConfig.Features"/>.</summary>
    public List<string> Features { get; set; } = [];
    /// <summary>Favour Sonnet (WOR-0289): see <see cref="ProjectConfig.FavourSonnet"/>. Written only when on.</summary>
    public bool FavourSonnet { get; set; }
    public List<ProjectRepo> Repos { get; set; } = [];
    /// <summary>Keys this Darg doesn't know, as read.</summary>
    public JsonObject Extra { get; set; } = new();

    /// <summary>The file in a project's <c>.darg</c> folder.</summary>
    public static string PathIn(string dargFolder) => Path.Combine(dargFolder, FileName);

    public static ProjectFileRead Read(string path)
    {
        if (!File.Exists(path)) return new(null, null, false);
        try { return FromText(File.ReadAllText(path), Path.GetFileName(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(null, $"{Path.GetFileName(path)} can't be read: {e.Message}", true);
        }
    }

    /// <summary>A project.json's text, read as <see cref="Read"/> reads the file; null text is a missing file.</summary>
    public static ProjectFileRead FromText(string? text, string name = FileName)
    {
        if (text is null) return new(null, null, false);
        try { return new(FromNode(Parse(text)), null, true); }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            return new(null, $"{name} can't be read: {e.Message}", true);
        }
    }

    /// <summary>What this process last wrote to each project.json, by full path (PRO-0010), so a watcher can tell Darg's
    /// own write from a pull's or an editor's.</summary>
    static readonly ConcurrentDictionary<string, string> Written = new(StringComparer.OrdinalIgnoreCase);

    static string Key(string path) { try { return Path.GetFullPath(path); } catch (Exception) { return path; } }

    /// <summary>Whether <paramref name="text"/>, found in the file at <paramref name="path"/>, is what this process last wrote
    /// there. Asked once per change seen: the record is forgotten either way, so an outside edit that later puts the same
    /// text back isn't taken for Darg's.</summary>
    public static bool TakeWritten(string path, string? text) =>
        Written.TryRemove(Key(path), out var mine) && text is not null && mine == text;

    /// <summary>Writes it to <paramref name="path"/>. A file there that can't be read is left as it was (an error); one that
    /// already says the same is left alone (no write, no new modified time).</summary>
    public ProjectFileWrite Write(string path)
    {
        JsonObject? disk = null;
        if (File.Exists(path))
        {
            try { disk = Parse(File.ReadAllText(path)); }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
            { return new(false, $"{Path.GetFileName(path)} can't be read, so it was left as it was: {e.Message}"); }
        }
        var node = ToNode(disk);
        if (disk is not null && JsonNode.DeepEquals(disk, node)) return new(false, null);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                var text = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                Written[Key(path)] = text; // before the rename, so a watcher seeing the new file finds it was Darg's
                File.Move(temp, path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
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

    /// <summary>The JSON to write: this file's own keys, then the unknown keys read and those of the file on disk.</summary>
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

/// <summary>What a change to a running project's project.json means (<see cref="ProjectFileWatch.Changed"/>): the project's
/// settings as the file now has them (<see cref="Config"/>, a copy; the running one is never touched), which of them changed,
/// or why the file couldn't be read.</summary>
public sealed record ProjectFileChange(ProjectConfig Config, IReadOnlyList<string> Changed, string? Error)
{
    /// <summary>"commit rules and commands": what changed, for the footer line.</summary>
    public string What => Changed.Count switch
    {
        0 => "nothing Darg uses",
        1 => Changed[0],
        _ => string.Join(", ", Changed.Take(Changed.Count - 1)) + " and " + Changed[^1],
    };
}

/// <summary>
/// A project.json changing under a running Darg (PRO-0010; the plan's answer: the project reloads at once, as Setup's Apply
/// does). Pure over the texts: the desktop's watcher keeps the text its running project was last read or written from,
/// and asks this when the file's text changes.
/// </summary>
public static class ProjectFileWatch
{
    /// <summary>What each of <see cref="ProjectData.SharedKeys"/> is called in the footer, in the order they're named.</summary>
    static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name", ["color"] = "colour", ["commands"] = "commands", ["commits"] = "commit rules",
        ["preview"] = "preview", ["gitHub"] = "GitHub account", ["features"] = "features", ["favourSonnet"] = "favour Sonnet",
    };

    /// <summary>The project's settings with what the file says now, or null when there's nothing to take in: the text is the
    /// same, the file is gone (the settings stay as they are), it names another project's id, or it differs only in what Darg
    /// doesn't use (layout, another machine's repos, a newer Darg's keys). <paramref name="seen"/> is the text the running
    /// project was read from (null: there was no file), so what changed is told by the two files, not by how this machine's
    /// copy differs from them (a cwd kept absolute, say). A file that won't read is a change with its <see cref="ProjectFileChange.Error"/>.</summary>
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

    /// <summary>The labels of the shared settings that differ between two copies of a project, compared as project.json
    /// holds them (<see cref="SharedSettings.Changed"/>: a path spelt another way, or a rule keyed by path or by repo name,
    /// is no change).</summary>
    public static List<string> Differ(ProjectConfig a, ProjectConfig b) =>
        SharedSettings.Changed(a, b).Select(k => Labels.GetValueOrDefault(k, k)).ToList();

    /// <summary>A deep copy of a project's settings.</summary>
    public static ProjectConfig Copy(ProjectConfig p) => JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(p))!;
}
