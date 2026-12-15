using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Darg.Core.Sync;

/// <summary>One repo of a project in <c>synced/projects.json</c>: its folder's name and its <c>origin</c> URL, never a path.</summary>
public sealed class SyncedRepo
{
    public string Name { get; set; } = "";
    /// <summary>The origin remote's URL with no user or token in it; null when the repo has none, or its origin is a folder on
    /// the machine that wrote it (no use anywhere else).</summary>
    public string? Remote { get; set; }
}

/// <summary>One project in <c>synced/projects.json</c>, as the person has it on some machine.</summary>
public sealed class SyncedProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Color { get; set; }
    /// <summary>The gh account the project's GitHub calls sign in as (its repos are cloned as it); null: gh's active one.</summary>
    public string? Account { get; set; }
    public List<SyncedRepo> Repos { get; set; } = [];
}

/// <summary>A project removed everywhere (Setup's Remove everywhere): kept so a machine that still has it takes it off too,
/// and doesn't write it back into the list.</summary>
public sealed class RemovedProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The name of the machine it was removed on.</summary>
    public string? By { get; set; }
    public DateTimeOffset When { get; set; }
}

/// <summary>What <c>synced/projects.json</c> holds: every project the person has, in tab order (the array's order), and those
/// removed everywhere.</summary>
public sealed class ProjectList
{
    public List<SyncedProject> Projects { get; set; } = [];
    public List<RemovedProject> Removed { get; set; } = [];
}

/// <summary>A project this machine has whose listed repo isn't here (Site with no Workspace): the repo, to clone.</summary>
public sealed record RepoMissing(SyncedProject Listed, ProjectConfig Here, SyncedRepo Repo);

/// <summary>The synced project list (PER-0003, plan <c>docs/design/per-user-settings-sync.md</c>), read against this machine:
/// which listed projects it lacks entirely, which repos of the ones it has aren't here, and which of its projects were removed
/// everywhere on another machine. <see cref="Write"/> keeps <c>synced/projects.json</c> up to date from instance.json; a
/// project removed here only stays in the list (so it shows under "On your other machine"), one removed everywhere leaves it
/// for a <see cref="RemovedProject"/> line that <see cref="DropRemoved"/> applies on the other machine.</summary>
public sealed class SyncedProjects
{
    public const string FileName = "projects.json";

    /// <summary>Listed projects this machine has none of, in the list's order.</summary>
    public IReadOnlyList<SyncedProject> Missing { get; }
    /// <summary>Repos of projects here that this machine doesn't have, by project in the list's order.</summary>
    public IReadOnlyList<RepoMissing> ReposMissing { get; }
    /// <summary>Projects here that another machine removed everywhere.</summary>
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

    /// <summary>The list: empty when there is no file yet, null when there is one that won't read (half written by a sync, or
    /// edited badly), which <see cref="Write"/> then leaves alone rather than lose the other machine's projects.</summary>
    public static ProjectList? Read(string instanceFolder)
    {
        var path = FilePath(instanceFolder);
        try
        {
            if (!File.Exists(path)) return new ProjectList();
            var list = JsonSerializer.Deserialize<ProjectList>(File.ReadAllText(path), Json);
            if (list is null) return null;
            list.Projects = [.. list.Projects.Where(p => p is { Id.Length: > 0 })];
            foreach (var p in list.Projects) p.Repos = [.. (p.Repos ?? []).Where(r => r is { Name.Length: > 0 })];
            list.Removed = [.. (list.Removed ?? []).Where(r => r is { Id.Length: > 0 })];
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The list read against <paramref name="config"/>, this machine's projects. A listed project is here when a
    /// project has its id, else when one of its repos here has one of the listed project's remotes; a listed repo is here when
    /// a repo of the project here (one that exists) has its folder name, else its remote. <paramref name="originOf"/> reads a
    /// repo's origin as configured (<see cref="ProjectData.RemoteOf"/>, read from its git config, before any insteadOf).</summary>
    public static SyncedProjects For(ProjectList list, InstanceConfig config, Func<string, string?>? originOf = null)
    {
        originOf ??= ProjectData.RemoteOf;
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
                ?? (keys.Count == 0 ? null : config.Projects.FirstOrDefault(p => p.ExistingRepos().Any(r => OriginKey(r) is { } k && keys.Contains(k))));
            if (here is null) { missing.Add(listed); continue; }
            var have = here.ExistingRepos();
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

    /// <summary>Writes the list from this machine's projects (<paramref name="config"/>), keeping what it already held of other
    /// machines' projects: a listed project this machine hasn't (never set up here, or removed here only) stays where it was
    /// among the others. Each project here is written with its id, name, colour, gh account and per repo its folder name and
    /// origin URL (for a repo not on this machine, the URL the list already had), and any repo the list had for it that this
    /// machine's instance.json doesn't name stays; no path. <paramref name="removeEverywhere"/>
    /// takes those ids off the list and records them as removed, by this machine; a project here whose id is recorded as
    /// removed isn't written back (<see cref="DropRemoved"/> takes it off this machine) unless it is in
    /// <paramref name="added"/>, the projects just added in Setup, which takes it off the removed list. The file is written
    /// only when what it holds changes, so a start with nothing new makes no change to sync. Returns whether it wrote; a list
    /// that won't read is left as it is.</summary>
    public static bool Write(InstanceConfig config, string instanceFolder, string machine, IEnumerable<string>? removeEverywhere = null,
        IEnumerable<string>? added = null, Func<string, string?>? originOf = null)
    {
        var instance = instanceFolder;
        lock (Gate)
        {
            var old = Read(instance);
            if (old is null) return false;
            var next = Build(old, config.Projects, removeEverywhere ?? [], added ?? [], originOf ?? ProjectData.RemoteOf,
                machine, DateTimeOffset.Now);
            var path = FilePath(instance);
            var text = JsonSerializer.Serialize(next, Json);
            try
            {
                if (File.Exists(path) && File.ReadAllText(path) == text) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, text);
                File.Move(temp, path, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    static readonly object Gate = new();
    static Task _queue = Task.CompletedTask;

    /// <summary><see cref="Write"/> on a pool thread (it runs git per repo), after any write queued before it; the projects are
    /// copied now, so later changes to <paramref name="config"/> don't reach it. Never throws.</summary>
    public static Task WriteLater(InstanceConfig config, string instance, string machine, IEnumerable<string>? removeEverywhere = null, IEnumerable<string>? added = null)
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
                try { Write(copy, instance, machine, remove, add); }
                catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { } // a list not written this time is written at the next save or start
            }, TaskScheduler.Default);
    }

    internal static ProjectList Build(ProjectList old, IReadOnlyList<ProjectConfig> projects, IEnumerable<string> removeEverywhere,
        IEnumerable<string> added, Func<string, string?> originOf, string machine, DateTimeOffset now)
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
                var remote = Directory.Exists(path) ? Clean(originOf(path))
                    : was?.Repos.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Remote;
                repos.Add(new SyncedRepo { Name = name, Remote = remote });
            }
            // a repo another machine listed that this one doesn't name stays (it is the one this machine lacks, to clone)
            foreach (var r in was?.Repos ?? [])
                if (!repos.Any(x => x.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase))) repos.Add(new SyncedRepo { Name = r.Name, Remote = r.Remote });
            here.Add(new SyncedProject { Id = p.Id, Name = p.Name, Color = p.Color, Account = p.GitHub, Repos = repos });
        }

        // the projects here in this machine's order; each listed one it hasn't stays just after the one it followed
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

    /// <summary>Takes the projects another machine removed everywhere off this one: out of <paramref name="config"/> and, when
    /// any went, instance.json saved without them (their boards, notes and repos stay as they are). Returns a line for the
    /// footer, or "".</summary>
    public static string DropRemoved(InstanceConfig config, string instanceFolder)
    {
        var instance = instanceFolder;
        if (Read(instance) is not { Removed.Count: > 0 } list) return "";
        var drop = config.Projects.Where(p => list.Removed.Any(r => r.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))).ToList();
        if (drop.Count == 0) return "";
        foreach (var p in drop) config.Projects.Remove(p);
        config.Save(instance);
        var by = list.Removed.Where(r => drop.Any(p => p.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.By).Where(b => !string.IsNullOrWhiteSpace(b)).Distinct().ToList();
        var names = drop.Select(p => p.Name).ToList();
        var which = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        return $"Took {which} off this machine: removed everywhere{(by.Count == 1 ? " on " + by[0] : "")}. {(names.Count == 1 ? "Its" : "Their")} files are as they were.";
    }

    /// <summary>A remote URL fit to travel: null for none, or for a folder on this machine (a path, <c>file:</c>), and with any
    /// user name or token taken out of an http(s) URL.</summary>
    public static string? Clean(string? url)
    {
        url = url?.Trim();
        if (string.IsNullOrEmpty(url)) return null;
        if (Regex.IsMatch(url, @"^([A-Za-z]:[\\/]|[\\/]|\.|~|file:)", RegexOptions.IgnoreCase)) return null;
        return Regex.Replace(url, @"^(https?://)[^/@]+@", "$1", RegexOptions.IgnoreCase);
    }

    /// <summary>A remote for comparing, as project.json's repos are compared (<see cref="ProjectDetect.RemoteKey"/>):
    /// <c>https://github.com/o/r.git</c> and <c>git@github.com:o/r</c> are both <c>github.com/o/r</c>.</summary>
    static string? Key(string? url) => ProjectDetect.RemoteKey(url);
}
