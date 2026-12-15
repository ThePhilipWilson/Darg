using System.Text.Json;
using System.Text.Json.Nodes;
using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>PRO-0002: a project's own settings load from and save to <c>.darg/project.json</c> in its first repo, and
/// instance.json keeps only where things are on this machine.</summary>
public class InstanceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-inst-" + Guid.NewGuid().ToString("N"));
    readonly string _instance, _repo, _other;

    public InstanceTests()
    {
        _instance = Path.Combine(_dir, "home");
        _repo = Path.Combine(_dir, "Site");
        _other = Path.Combine(_dir, "Workspace");
        Directory.CreateDirectory(_instance);
        Directory.CreateDirectory(Path.Combine(_repo, ".git"));
        File.WriteAllText(Path.Combine(_repo, ".git", "config"),
            "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://github.com/example-studio/site.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
        Directory.CreateDirectory(_other);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string InstanceJson => InstanceConfig.FilePath(_instance);
    string ProjectJson => Path.Combine(_repo, ".darg", "project.json");

    ProjectConfig Full() => new()
    {
        Id = "site", Name = "Site", Color = "#123456", GitHub = "example-studio",
        Repos = [_repo, _other],
        Boards = Path.Combine(_dir, "boards"), Notes = Path.Combine(_dir, "notes"), Docs = Path.Combine(_dir, "docs"),
        Commands = [new() { Name = "Dev", Command = "npm run dev", Cwd = "web" }, new() { Name = "Open", Command = "open .", Os = "mac" }],
        Commits = new() { ["Site"] = "push", ["docs"] = "ask" },
        Preview = new() { Command = "npm run dev", Cwd = "web", Url = "http://localhost:3000" },
        Features = ["board", "docs"],
        MaxAgents = 3,
    };

    static string Json(ProjectConfig p) => JsonSerializer.Serialize(p);

    static JsonObject Entry(string instanceJson) =>
        (JsonNode.Parse(File.ReadAllText(instanceJson))!["projects"] as JsonArray)![0]!.AsObject();

    [Fact]
    public void Save_splits_a_project_into_project_json_and_paths_in_instance_json_and_loads_it_back_equal()
    {
        var project = Full();
        new InstanceConfig { Projects = [project, new() { Id = "b", Name = "B", Repos = [Path.Combine(_dir, "nowhere")] }] }.Save(_instance);

        Assert.True(File.Exists(ProjectJson));
        var file = ProjectFile.Read(ProjectJson).File!;
        Assert.Equal("site", file.Id);
        Assert.Equal("Site", file.Name);
        Assert.Equal("#123456", file.Color);
        Assert.Equal("example-studio", file.GitHub);
        Assert.Equal(["Dev", "Open"], file.Commands.Select(c => c.Name));
        Assert.Equal("mac", file.Commands[1].Os);
        Assert.Equal("push", file.Commits["Site"]);
        Assert.Equal("http://localhost:3000", file.Preview!.Url);
        Assert.Equal(["board", "docs"], file.Features);
        Assert.Equal(["Site", "Workspace"], file.Repos.Select(r => r.Folder));
        Assert.Equal("https://github.com/example-studio/site.git", file.Repos[0].Remote);
        Assert.DoesNotContain(_dir, File.ReadAllText(ProjectJson).Replace("\\\\", "\\"), StringComparison.OrdinalIgnoreCase);

        // instance.json: only where things are here (and the machine-local settings), no shared ones
        var entry = Entry(InstanceJson);
        Assert.Equal(new[] { "boards", "docs", "id", "maxAgents", "notes", "repos" }, entry.Select(k => k.Key).Order(StringComparer.Ordinal));
        foreach (var key in new[] { "name", "color", "commands", "commits", "preview", "gitHub", "features" })
            Assert.False(entry.ContainsKey(key), $"instance.json still has {key}");
        // a project with no repo here stays whole
        var b = (JsonNode.Parse(File.ReadAllText(InstanceJson))!["projects"] as JsonArray)![1]!.AsObject();
        Assert.Equal("B", (string?)b["name"]);

        var back = InstanceConfig.Load(_instance);
        Assert.Equal(Json(project), Json(back.Projects[0]));
        Assert.Equal("B", back.Projects[1].Name);
    }

    [Fact]
    public void Project_json_wins_over_a_leftover_key_in_instance_json()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        var root = JsonNode.Parse(File.ReadAllText(InstanceJson))!.AsObject();
        var entry = (root["projects"] as JsonArray)![0]!.AsObject();
        entry["name"] = "Old name";
        entry["color"] = "#000000";
        entry["commands"] = new JsonArray(new JsonObject { ["name"] = "Stale", ["command"] = "stale" });
        entry["gitHub"] = "someone-else";
        File.WriteAllText(InstanceJson, root.ToJsonString());

        var p = InstanceConfig.Load(_instance).Projects[0];
        Assert.Equal("Site", p.Name);
        Assert.Equal("#123456", p.Color);
        Assert.Equal(["Dev", "Open"], p.Commands.Select(c => c.Name));
        Assert.Equal("example-studio", p.GitHub);

        // and the next save cleans the leftovers out
        InstanceConfig.Load(_instance).Save(_instance);
        Assert.False(Entry(InstanceJson).ContainsKey("name"));
        Assert.False(Entry(InstanceJson).ContainsKey("commands"));
    }

    [Fact]
    public void A_project_with_no_file_reads_as_instance_json_has_it()
    {
        var old = Full();
        File.WriteAllText(InstanceJson, JsonSerializer.Serialize(new InstanceConfig { Projects = [old] },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var p = InstanceConfig.Load(_instance).Projects[0];
        Assert.False(File.Exists(ProjectJson));
        Assert.Equal(Json(old), Json(p));
    }

    [Fact]
    public void The_first_split_keeps_a_backup_and_a_second_save_leaves_project_json_untouched()
    {
        File.WriteAllText(InstanceJson, JsonSerializer.Serialize(new InstanceConfig { Projects = [Full()] },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var before = File.ReadAllText(InstanceJson);
        InstanceConfig.Load(_instance).Save(_instance);
        Assert.Equal(before, File.ReadAllText(InstanceJson + ".bak"));

        var stamp = File.GetLastWriteTimeUtc(ProjectJson);
        Thread.Sleep(50);
        InstanceConfig.Load(_instance).Save(_instance);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(ProjectJson));
    }

    [Fact]
    public void A_cwd_under_the_first_repo_is_written_relative_and_still_resolves_there()
    {
        var p = Full();
        p.Commands = [new() { Name = "Tests", Command = "dotnet test", Cwd = Path.Combine(_repo, "src", "app") }];
        p.Preview = new() { Command = "npm run dev", Cwd = _repo };
        new InstanceConfig { Projects = [p] }.Save(_instance);

        var file = ProjectFile.Read(ProjectJson).File!;
        Assert.Equal("src/app", file.Commands[0].Cwd);
        Assert.Equal(".", file.Preview!.Cwd);
        var back = InstanceConfig.Load(_instance).Projects[0];
        Assert.Equal(Path.GetFullPath(Path.Combine(_repo, "src", "app")),
            Path.GetFullPath(Path.Combine(back.WorkingFolder(_instance), back.Commands[0].Cwd!)));
    }

    [Fact]
    public void A_broken_project_json_is_left_as_it_was_and_the_settings_stay_in_instance_json()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectJson)!);
        File.WriteAllText(ProjectJson, "{ not json");
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        Assert.Equal("{ not json", File.ReadAllText(ProjectJson));
        Assert.Equal("Site", (string?)Entry(InstanceJson)["name"]);
        Assert.Equal("Site", InstanceConfig.Load(_instance).Projects[0].Name);
    }

    [Fact]
    public void Two_projects_on_one_repo_never_take_each_others_file()
    {
        var a = Full();
        var b = new ProjectConfig { Id = "other", Name = "Other", Repos = [_repo], Commands = [new() { Name = "X", Command = "x" }] };
        new InstanceConfig { Projects = [a, b] }.Save(_instance);
        Assert.Equal("site", ProjectFile.Read(ProjectJson).File!.Id);
        var back = InstanceConfig.Load(_instance);
        Assert.Equal("Site", back.Projects[0].Name);
        Assert.Equal("Other", back.Projects[1].Name);
        Assert.Equal(["X"], back.Projects[1].Commands.Select(c => c.Name));
    }

    [Fact]
    public void A_repo_only_another_machine_has_stays_listed_in_project_json()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        var file = ProjectFile.Read(ProjectJson).File!;
        file.Repos.Add(new() { Folder = "MacOnly", Remote = "https://github.com/example-studio/mac.git" });
        file.Write(ProjectJson);
        InstanceConfig.Load(_instance).Save(_instance);
        Assert.Equal(["Site", "Workspace", "MacOnly"], ProjectFile.Read(ProjectJson).File!.Repos.Select(r => r.Folder));
    }

    // PRO-0009: the last project.json read is kept in the instance folder and stands in for it while the first repo isn't here.

    string Kept => ProjectData.KeptCopy(_instance, "site");
    string Away => Path.Combine(_dir, "Site-elsewhere");

    /// <summary>The first repo leaves this machine (its folder moved aside, project.json and all).</summary>
    void RepoGoes() => Directory.Move(_repo, Away);
    void RepoComesBack() => Directory.Move(Away, _repo);

    [Fact]
    public void A_project_whose_first_repo_is_missing_opens_from_the_kept_copy_and_prefers_the_file_once_it_is_back()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        InstanceConfig.Load(_instance);
        Assert.True(File.Exists(Kept));
        RepoGoes();

        // instance.json holds only paths now, so everything shared comes from the copy
        Assert.False(Entry(InstanceJson).ContainsKey("commands"));
        var p = InstanceConfig.Load(_instance).Projects[0];
        Assert.Equal("Site", p.Name);
        Assert.Equal("#123456", p.Color);
        Assert.Equal("example-studio", p.GitHub);
        Assert.Equal(["Dev", "Open"], p.Commands.Select(c => c.Name));
        Assert.Equal(["board", "docs"], p.Features);
        Assert.Equal("push", p.Commits!["Site"]);
        Assert.Equal("http://localhost:3000", p.Preview!.Url);

        // the repo comes back changed (the other machine renamed the project and added a command): the file wins
        var moved = Path.Combine(Away, ".darg", "project.json");
        var file = ProjectFile.Read(moved).File!;
        file.Name = "Site (renamed)";
        file.Commands.Add(new() { Name = "Test", Command = "npm test" });
        file.Write(moved);
        RepoComesBack();

        p = InstanceConfig.Load(_instance).Projects[0];
        Assert.Equal("Site (renamed)", p.Name);
        Assert.Equal(["Dev", "Open", "Test"], p.Commands.Select(c => c.Name));
        // and the copy now says what the file says
        Assert.Equal(File.ReadAllText(ProjectJson), File.ReadAllText(Kept));
    }

    [Fact]
    public void An_edit_made_while_the_repo_is_missing_shows_on_the_next_load_and_never_reaches_the_repo()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        InstanceConfig.Load(_instance);
        RepoGoes();
        var repoFile = File.ReadAllText(Path.Combine(Away, ".darg", "project.json"));

        var config = InstanceConfig.Load(_instance);
        config.Projects[0].Commands.Add(new() { Name = "Lint", Command = "npm run lint" });
        config.Save(_instance);

        Assert.Equal(["Dev", "Open", "Lint"], InstanceConfig.Load(_instance).Projects[0].Commands.Select(c => c.Name));
        Assert.Equal("site", ProjectFile.Read(Kept).File!.Id);
        // with no repo here the entry stays whole in instance.json, as for any project with no repo here
        Assert.Equal("Site", (string?)Entry(InstanceJson)["name"]);
        // nothing was written to the repo, nor to the second repo, which is still here
        Assert.Equal(repoFile, File.ReadAllText(Path.Combine(Away, ".darg", "project.json")));
        Assert.False(File.Exists(Path.Combine(_other, ".darg", "project.json")));

        // the repo is back: its file wins over the edit made meanwhile
        RepoComesBack();
        Assert.Equal(["Dev", "Open"], InstanceConfig.Load(_instance).Projects[0].Commands.Select(c => c.Name));
    }

    [Fact]
    public void With_the_first_repo_missing_a_second_repo_here_is_never_read_or_given_a_project_json()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        InstanceConfig.Load(_instance);
        // a stray project.json in the second repo, naming this project with other settings
        var stray = new ProjectFile { Id = "site", Name = "From the second repo" };
        stray.Write(Path.Combine(_other, ".darg", "project.json"));
        RepoGoes();

        var config = InstanceConfig.Load(_instance);
        Assert.Equal("Site", config.Projects[0].Name);
        config.Save(_instance);
        Assert.Equal("From the second repo", ProjectFile.Read(Path.Combine(_other, ".darg", "project.json")).File!.Name);
    }

    [Fact]
    public void With_the_repo_here_the_copy_is_never_read_and_is_replaced_by_the_files_next_read()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance);
        InstanceConfig.Load(_instance);
        var copy = File.ReadAllText(Kept);
        File.Delete(ProjectJson);

        // the repo is here with no project.json (a clone before its .darg synced): instance.json is all there is
        var p = InstanceConfig.Load(_instance).Projects[0];
        Assert.Empty(p.Commands);
        // but the copy is still there, untouched, until a file is read again
        Assert.Equal(copy, File.ReadAllText(Kept));
        new ProjectFile { Id = "site", Name = "Fresh" }.Write(ProjectJson);
        Assert.Equal("Fresh", InstanceConfig.Load(_instance).Projects[0].Name);
        Assert.Equal("Fresh", ProjectFile.Read(Kept).File!.Name);
    }

    [Fact]
    public void A_project_with_no_kept_copy_and_no_repo_here_reads_as_instance_json_has_it()
    {
        var old = Full();
        old.Repos = [Path.Combine(_dir, "nowhere")];
        File.WriteAllText(InstanceJson, JsonSerializer.Serialize(new InstanceConfig { Projects = [old] },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var p = InstanceConfig.Load(_instance).Projects[0];
        Assert.Equal(Json(old), Json(p));
        Assert.False(File.Exists(Kept));
    }
}
