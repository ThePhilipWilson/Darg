using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Darg.Core.Sync;

public sealed class SyncedRepo
{
    public string Name { get; set; } = "";
    public string? Remote { get; set; }
}

public sealed class SyncedProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Color { get; set; }
    public string? Account { get; set; }
    public List<SyncedRepo> Repos { get; set; } = [];
}

public sealed class RemovedProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? By { get; set; }
    public DateTimeOffset When { get; set; }
}

public sealed class ProjectList
{
    public List<SyncedProject> Projects { get; set; } = [];
    public List<RemovedProject> Removed { get; set; } = [];
}

public sealed record RepoMissing(SyncedProject Listed, ProjectConfig Here, SyncedRepo Repo);

public sealed class SyncedProjects
{
    public const string FileName = "projects.json";

    public IReadOnlyList<SyncedProject> Missing { get; }
    public IReadOnlyList<RepoMissing> ReposMissing { get; }
    public IReadOnlyList<ProjectConfig> RemovedElsewhere { get; }

    SyncedProjects(List<SyncedProject> missing, List<RepoMissing> repos, List<ProjectConfig> removed) =>
        (Missing, ReposMissing, RemovedElsewhere) = (missing, repos, removed);

    public static string FilePath(string instanceFolder) => SyncedFolder.File(FileName, instanceFolder);

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ProjectList? Read(string instanceFolder, IFileStore files)
    {
        var path = FilePath(instanceFolder);
        try
        {
            if (!files.Exists(path)) return new ProjectList();
            var list = JsonSerializer.Deserialize<ProjectList>(files.ReadAllText(path), Json);
            if (list is null) return null;
            list.Projects = [.. list.Projects.Where(p => p is { Id.Length: > 0 })];
            foreach (var p in list.Projects) p.Repos = [.. (p.Repos ?? []).Where(r => r is { Name.Length: > 0 })];
            list.Removed = [.. (list.Removed ?? []).Where(r => r is { Id.Length: > 0 })];
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static SyncedProjects For(ProjectList list, InstanceConfig config, IFileStore files, Func<string, string?>? originOf = null)
    {
        originOf ??= r => ProjectData.RemoteOf(r);
        var origins = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? OriginKey(string repo)
        {
            if (!origins.TryGetValue(repo, out var key)) origins[repo] = key = Clean(originOf(repo)) is { } url ? Key(url) : null;
            return key;
        }
        var removed = list.Removed.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = new List<SyncedProject>();
        var repos = new List<RepoMissing>();
        foreach (var listed in list.Projects)
        {
            if (removed.Contains(listed.Id)) continue;
            var keys = listed.Repos.Where(r => r.Remote is not null).Select(r => Key(r.Remote)).OfType<string>().ToHashSet();
            var here = config.Projects.FirstOrDefault(p => p.Id.Equals(listed.Id, StringComparison.OrdinalIgnoreCase))
                ?? (keys.Count == 0 ? null : config.Projects.FirstOrDefault(p => p.ExistingRepos(files).Any(r => OriginKey(r) is { } k && keys.Contains(k))));
            if (here is null) { missing.Add(listed); continue; }
            var have = here.ExistingRepos(files);
            foreach (var repo in listed.Repos)
            {
                var found = have.Any(r => ProjectConfig.RepoName(r).Equals(repo.Name, StringComparison.OrdinalIgnoreCase))
                    || (Key(repo.Remote) is { } want && have.Any(r => OriginKey(r) == want));
                if (!found) repos.Add(new RepoMissing(listed, here, repo));
            }
        }
        var gone = config.Projects.Where(p => removed.Contains(p.Id)).ToList();
        return new SyncedProjects(missing, repos, gone);
    }

    public static bool Write(InstanceConfig config, string instanceFolder, IFileStore files, string machine, IEnumerable<string>? removeEverywhere = null,
        IEnumerable<string>? added = null, Func<string, string?>? originOf = null, TimeProvider? clock = null)
    {
        var instance = instanceFolder;
        lock (Gate)
        {
            var old = Read(instance, files);
            if (old is null) return false;
            var next = Build(old, config.Projects, removeEverywhere ?? [], added ?? [], originOf ?? (r => ProjectData.RemoteOf(r)),
                machine, (clock ?? TimeProvider.System).GetLocalNow(), files);
            var path = FilePath(instance);
            var text = JsonSerializer.Serialize(next, Json);
            try
            {
                if (files.Exists(path) && files.ReadAllText(path) == text) return false;
                files.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                files.WriteAllText(temp, text);
                files.Move(temp, path, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    static readonly object Gate = new();
    static Task _queue = Task.CompletedTask;

    public static Task WriteLater(InstanceConfig config, string instance, IFileStore files, string machine, IEnumerable<string>? removeEverywhere = null, IEnumerable<string>? added = null)
    {
        var copy = new InstanceConfig
        {
            Name = config.Name,
            Projects = [.. config.Projects.Select(p => new ProjectConfig { Id = p.Id, Name = p.Name, Color = p.Color, GitHub = p.GitHub, Repos = [.. p.Repos] })],
        };
        var remove = removeEverywhere?.ToList() ?? [];
        var add = added?.ToList() ?? [];
        lock (Gate)
            return _queue = _queue.ContinueWith(_ =>
            {
                try { Write(copy, instance, files, machine, remove, add); }
                catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
            }, TaskScheduler.Default);
    }

    internal static ProjectList Build(ProjectList old, IReadOnlyList<ProjectConfig> projects, IEnumerable<string> removeEverywhere,
        IEnumerable<string> added, Func<string, string?> originOf, string machine, DateTimeOffset now, IFileStore files)
    {
        var removed = old.Removed.Select(r => new RemovedProject { Id = r.Id, Name = r.Name, By = r.By, When = r.When }).ToList();
        foreach (var id in removeEverywhere.Where(i => i.Length > 0))
        {
            var name = old.Projects.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name
                ?? projects.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;
            removed.RemoveAll(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            removed.Add(new RemovedProject { Id = id, Name = name, By = machine, When = now });
        }
        var addedHere = added.ToHashSet(StringComparer.OrdinalIgnoreCase);
        removed.RemoveAll(r => addedHere.Contains(r.Id) && projects.Any(p => p.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase)));
        var gone = removed.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var here = new List<SyncedProject>();
        foreach (var p in projects)
        {
            if (p.Id.Length == 0 || gone.Contains(p.Id) || here.Any(h => h.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))) continue;
            var was = old.Projects.FirstOrDefault(o => o.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
            var repos = new List<SyncedRepo>();
            foreach (var path in p.Repos)
            {
                var name = ProjectConfig.RepoName(path);
                if (name.Length == 0 || repos.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                var remote = files.DirectoryExists(path) ? Clean(originOf(path))
                    : was?.Repos.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Remote;
                repos.Add(new SyncedRepo { Name = name, Remote = remote });
            }
            foreach (var r in was?.Repos ?? [])
                if (!repos.Any(x => x.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase))) repos.Add(new SyncedRepo { Name = r.Name, Remote = r.Remote });
            here.Add(new SyncedProject { Id = p.Id, Name = p.Name, Color = p.Color, Account = p.GitHub, Repos = repos });
        }

        var list = new List<SyncedProject>(here);
        var at = 0;
        foreach (var o in old.Projects)
        {
            var i = list.FindIndex(p => p.Id.Equals(o.Id, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) { at = Math.Max(at, i + 1); continue; }
            if (gone.Contains(o.Id)) continue;
            list.Insert(at++, o);
        }
        return new ProjectList { Projects = list, Removed = removed };
    }

    public static string DropRemoved(InstanceConfig config, string instanceFolder, IFileStore files)
    {
        var instance = instanceFolder;
        if (Read(instance, files) is not { Removed.Count: > 0 } list) return "";
        var drop = config.Projects.Where(p => list.Removed.Any(r => r.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))).ToList();
        if (drop.Count == 0) return "";
        foreach (var p in drop) config.Projects.Remove(p);
        config.Save(instance, files);
        var by = list.Removed.Where(r => drop.Any(p => p.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.By).Where(b => !string.IsNullOrWhiteSpace(b)).Distinct().ToList();
        var names = drop.Select(p => p.Name).ToList();
        var which = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        return $"Took {which} off this machine: removed everywhere{(by.Count == 1 ? " on " + by[0] : "")}. {(names.Count == 1 ? "Its" : "Their")} files are as they were.";
    }

    public static string? Clean(string? url)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url)) return null;
        if (Regex.IsMatch(url, @"^([A-Za-z]:[\\/]|[\\/]|\.|~|file:)", RegexOptions.IgnoreCase)) return null;
        return Regex.Replace(url, @"^(https?://)[^/@]+@", "$1", RegexOptions.IgnoreCase);
    }

    static string? Key(string? url) => ProjectDetect.RemoteKey(url);
}
