using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Darg.Core.Projects;

public static class SharedSettings
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly Dictionary<string, Action<ProjectConfig, ProjectConfig>> Take = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = (to, from) => to.Name = from.Name,
        ["color"] = (to, from) => to.Color = from.Color,
        ["commands"] = (to, from) => to.Commands = from.Commands,
        ["commits"] = (to, from) => to.Commits = from.Commits,
        ["preview"] = (to, from) => to.Preview = from.Preview,
        ["gitHub"] = (to, from) => to.GitHub = from.GitHub,
        ["features"] = (to, from) => to.Features = from.Features,
        ["favourSonnet"] = (to, from) => to.FavourSonnet = from.FavourSonnet,
    };

    public static Dictionary<string, string> Shared(ProjectConfig p)
    {
        var node = JsonSerializer.SerializeToNode(p, Json)!.AsObject();
        var repo = ProjectData.FirstRepo(p);
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in ProjectData.SharedKeys)
        {
            var value = node[key]?.DeepClone();
            if (repo is not null && value is JsonArray commands && key == "commands")
                foreach (var c in commands.OfType<JsonObject>()) Relative(c, repo);
            if (repo is not null && value is JsonObject preview && key == "preview") Relative(preview, repo);
            if (key == "commits")
                value = Commits.ForFile(p) is { Count: > 0 } rules
                    ? new JsonObject(rules.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(r => KeyValuePair.Create(r.Key.ToLowerInvariant(), (JsonNode?)JsonValue.Create(r.Value))))
                    : null;
            parts[key] = value?.ToJsonString() ?? "null";
        }
        return parts;
    }

    static void Relative(JsonObject o, string repo)
    {
        if (o["cwd"] is JsonValue v && v.TryGetValue<string>(out var cwd)) o["cwd"] = ProjectData.RelativeTo(repo, cwd);
    }

    public static string Machine(ProjectConfig p)
    {
        var node = JsonSerializer.SerializeToNode(p, Json)!.AsObject();
        foreach (var key in ProjectData.SharedKeys) node.Remove(key);
        return node.ToJsonString();
    }

    public static bool Same(ProjectConfig a, ProjectConfig b) => Machine(a) == Machine(b) && SharedSame(a, b);

    public static bool SharedSame(ProjectConfig a, ProjectConfig b) => Changed(a, b).Count == 0;

    public static List<string> Changed(ProjectConfig before, ProjectConfig after)
    {
        var (a, b) = (Shared(before), Shared(after));
        return ProjectData.SharedKeys.Where(k => a[k] != b[k]).ToList();
    }

    public static List<string> TakeUnchanged(ProjectConfig edited, ProjectConfig opened, string instanceFolder, IFileStore files)
    {
        var disk = new ProjectConfig { Id = edited.Id, Repos = [.. edited.Repos] };
        if (!ProjectData.ReadSettings(disk, instanceFolder, files)) return [];
        var (was, now, there) = (Shared(opened), Shared(edited), Shared(disk));
        var taken = new List<string>();
        foreach (var key in ProjectData.SharedKeys)
        {
            if (was[key] != now[key] || now[key] == there[key]) continue;
            Take[key](edited, disk);
            taken.Add(key);
        }
        return taken;
    }

    public static SettingsPlace Place(ProjectConfig p, IFileStore files)
    {
        if (ProjectData.SettingsFile(p, files) is not { } path)
            return new(null, false, "No repo of this project is on this machine yet, so all its settings stay here, in instance.json.");
        var read = ProjectFile.Read(path, files);
        if (read.Error is not null)
            return new(path, false, $"Its project.json won't read ({read.Error}), so Save keeps these settings in instance.json and leaves that file as it is.");
        if (read.File is { Id.Length: > 0 } f && !string.Equals(f.Id, p.Id, StringComparison.OrdinalIgnoreCase) && p.Id.Length > 0)
            return new(path, false, $"Its first repo's project.json is project {f.Id}'s, so this project's settings stay in instance.json.");
        var repo = ProjectConfig.RepoName(Path.GetDirectoryName(Path.GetDirectoryName(path))!);
        var shared = $"Kept in {repo}/.darg/project.json, so the other machine has them too: name, colour, features, saved commands, commit rules, preview and GitHub account"
            + (read.Exists ? "." : " (written there when you save).")
            + " Folders and the rest are this machine's, in instance.json.";
        return new(read.Exists ? path : null, true, shared);
    }

    public static string PreviewLine(PreviewConfig? preview)
    {
        if (preview is null || (string.IsNullOrWhiteSpace(preview.Command) && string.IsNullOrWhiteSpace(preview.Url)))
            return "None set: the Site section runs the first repo's dev script, if it has one.";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(preview.Command)) parts.Add(preview.Command.Trim());
        if (!string.IsNullOrWhiteSpace(preview.Cwd) && preview.Cwd.Trim() != ".") parts.Add($"in {preview.Cwd.Trim()}");
        if (!string.IsNullOrWhiteSpace(preview.Url)) parts.Add($"at {preview.Url.Trim()}");
        return string.Join(" ", parts);
    }
}

public sealed record SettingsPlace(string? File, bool Shared, string Line);
