using System.Text.Json;
using System.Text.Json.Nodes;
using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class InstanceTests : IDisposable
{
    readonly MemoryFileStore _fs = new();
    readonly string _dir = Path.GetFullPath("/mem/inst");
    readonly string _instance, _repo, _other;

    public InstanceTests()
    {
        _instance = Path.Combine(_dir, "home");
        _repo = Path.Combine(_dir, "Site");
        _other = Path.Combine(_dir, "Workspace");
        _fs.CreateDirectory(_instance);
        _fs.CreateDirectory(Path.Combine(_repo, ".git"));
        _fs.WriteAllText(Path.Combine(_repo, ".git", "config"),
            "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://github.com/example-studio/site.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
        _fs.CreateDirectory(_other);
    }

    public void Dispose() { }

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

    JsonObject Entry(string instanceJson) =>
        (JsonNode.Parse(_fs.ReadAllText(instanceJson))!["projects"] as JsonArray)![0]!.AsObject();

    [Fact]
    public void Save_splits_a_project_into_project_json_and_paths_in_instance_json_and_loads_it_back_equal()
    {
        var project = Full();
        new InstanceConfig { Projects = [project, new() { Id = "b", Name = "B", Repos = [Path.Combine(_dir, "nowhere")] }] }.Save(_instance, _fs);

        Assert.True(_fs.Exists(ProjectJson));
        var file = ProjectFile.Read(ProjectJson, _fs).File!;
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
        Assert.DoesNotContain(_dir, _fs.ReadAllText(ProjectJson).Replace("\\\\", "\\"), StringComparison.OrdinalIgnoreCase);

        var entry = Entry(InstanceJson);
        Assert.Equal(new[] { "boards", "docs", "id", "maxAgents", "notes", "repos" }, entry.Select(k => k.Key).Order(StringComparer.Ordinal));
        foreach (var key in new[] { "name", "color", "commands", "commits", "preview", "gitHub", "features" })
            Assert.False(entry.ContainsKey(key), $"instance.json still has {key}");
        var b = (JsonNode.Parse(_fs.ReadAllText(InstanceJson))!["projects"] as JsonArray)![1]!.AsObject();
        Assert.Equal("B", (string?)b["name"]);

        var back = InstanceConfig.Load(_instance, _fs);
        Assert.Equal(Json(project), Json(back.Projects[0]));
        Assert.Equal("B", back.Projects[1].Name);
    }

    [Fact]
    public void Project_json_wins_over_a_leftover_key_in_instance_json()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        var root = JsonNode.Parse(_fs.ReadAllText(InstanceJson))!.AsObject();
        var entry = (root["projects"] as JsonArray)![0]!.AsObject();
        entry["name"] = "Old name";
        entry["color"] = "#000000";
        entry["commands"] = new JsonArray(new JsonObject { ["name"] = "Stale", ["command"] = "stale" });
        entry["gitHub"] = "someone-else";
        _fs.WriteAllText(InstanceJson, root.ToJsonString());

        var p = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.Equal("Site", p.Name);
        Assert.Equal("#123456", p.Color);
        Assert.Equal(["Dev", "Open"], p.Commands.Select(c => c.Name));
        Assert.Equal("example-studio", p.GitHub);

        InstanceConfig.Load(_instance, _fs).Save(_instance, _fs);
        Assert.False(Entry(InstanceJson).ContainsKey("name"));
        Assert.False(Entry(InstanceJson).ContainsKey("commands"));
    }

    [Fact]
    public void A_project_with_no_file_reads_as_instance_json_has_it()
    {
        var old = Full();
        _fs.WriteAllText(InstanceJson, JsonSerializer.Serialize(new InstanceConfig { Projects = [old] },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var p = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.False(_fs.Exists(ProjectJson));
        Assert.Equal(Json(old), Json(p));
    }

    [Fact]
    public void The_first_split_keeps_a_backup_and_a_second_save_leaves_project_json_untouched()
    {
        _fs.WriteAllText(InstanceJson, JsonSerializer.Serialize(new InstanceConfig { Projects = [Full()] },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var before = _fs.ReadAllText(InstanceJson);
        InstanceConfig.Load(_instance, _fs).Save(_instance, _fs);
        Assert.Equal(before, _fs.ReadAllText(InstanceJson + ".bak"));

        var stamp = _fs.LastWriteUtc(ProjectJson);
        
        InstanceConfig.Load(_instance, _fs).Save(_instance, _fs);
        Assert.Equal(stamp, _fs.LastWriteUtc(ProjectJson));
    }

    [Fact]
    public void A_cwd_under_the_first_repo_is_written_relative_and_still_resolves_there()
    {
        var p = Full();
        p.Commands = [new() { Name = "Tests", Command = "dotnet test", Cwd = Path.Combine(_repo, "src", "app") }];
        p.Preview = new() { Command = "npm run dev", Cwd = _repo };
        new InstanceConfig { Projects = [p] }.Save(_instance, _fs);

        var file = ProjectFile.Read(ProjectJson, _fs).File!;
        Assert.Equal("src/app", file.Commands[0].Cwd);
        Assert.Equal(".", file.Preview!.Cwd);
        var back = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.Equal(Path.GetFullPath(Path.Combine(_repo, "src", "app")),
            Path.GetFullPath(Path.Combine(back.WorkingFolder(_instance, _fs), back.Commands[0].Cwd!)));
    }

    [Fact]
    public void A_broken_project_json_is_left_as_it_was_and_the_settings_stay_in_instance_json()
    {
        _fs.CreateDirectory(Path.GetDirectoryName(ProjectJson)!);
        _fs.WriteAllText(ProjectJson, "{ not json");
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        Assert.Equal("{ not json", _fs.ReadAllText(ProjectJson));
        Assert.Equal("Site", (string?)Entry(InstanceJson)["name"]);
        Assert.Equal("Site", InstanceConfig.Load(_instance, _fs).Projects[0].Name);
    }

    [Fact]
    public void Two_projects_on_one_repo_never_take_each_others_file()
    {
        var a = Full();
        var b = new ProjectConfig { Id = "other", Name = "Other", Repos = [_repo], Commands = [new() { Name = "X", Command = "x" }] };
        new InstanceConfig { Projects = [a, b] }.Save(_instance, _fs);
        Assert.Equal("site", ProjectFile.Read(ProjectJson, _fs).File!.Id);
        var back = InstanceConfig.Load(_instance, _fs);
        Assert.Equal("Site", back.Projects[0].Name);
        Assert.Equal("Other", back.Projects[1].Name);
        Assert.Equal(["X"], back.Projects[1].Commands.Select(c => c.Name));
    }

    [Fact]
    public void A_repo_only_another_machine_has_stays_listed_in_project_json()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        var file = ProjectFile.Read(ProjectJson, _fs).File!;
        file.Repos.Add(new() { Folder = "MacOnly", Remote = "https://github.com/example-studio/mac.git" });
        file.Write(ProjectJson, _fs);
        InstanceConfig.Load(_instance, _fs).Save(_instance, _fs);
        Assert.Equal(["Site", "Workspace", "MacOnly"], ProjectFile.Read(ProjectJson, _fs).File!.Repos.Select(r => r.Folder));
    }


    string Kept => ProjectData.KeptCopy(_instance, "site");
    string Away => Path.Combine(_dir, "Site-elsewhere");

    void RepoGoes() => _fs.MoveFolder(_repo, Away);
    void RepoComesBack() => _fs.MoveFolder(Away, _repo);

    [Fact]
    public void A_project_whose_first_repo_is_missing_opens_from_the_kept_copy_and_prefers_the_file_once_it_is_back()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        InstanceConfig.Load(_instance, _fs);
        Assert.True(_fs.Exists(Kept));
        RepoGoes();

        Assert.False(Entry(InstanceJson).ContainsKey("commands"));
        var p = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.Equal("Site", p.Name);
        Assert.Equal("#123456", p.Color);
        Assert.Equal("example-studio", p.GitHub);
        Assert.Equal(["Dev", "Open"], p.Commands.Select(c => c.Name));
        Assert.Equal(["board", "docs"], p.Features);
        Assert.Equal("push", p.Commits!["Site"]);
        Assert.Equal("http://localhost:3000", p.Preview!.Url);

        var moved = Path.Combine(Away, ".darg", "project.json");
        var file = ProjectFile.Read(moved, _fs).File!;
        file.Name = "Site (renamed)";
        file.Commands.Add(new() { Name = "Test", Command = "npm test" });
        file.Write(moved, _fs);
        RepoComesBack();

        p = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.Equal("Site (renamed)", p.Name);
        Assert.Equal(["Dev", "Open", "Test"], p.Commands.Select(c => c.Name));
        Assert.Equal(_fs.ReadAllText(ProjectJson), _fs.ReadAllText(Kept));
    }

    [Fact]
    public void An_edit_made_while_the_repo_is_missing_shows_on_the_next_load_and_never_reaches_the_repo()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        InstanceConfig.Load(_instance, _fs);
        RepoGoes();
        var repoFile = _fs.ReadAllText(Path.Combine(Away, ".darg", "project.json"));

        var config = InstanceConfig.Load(_instance, _fs);
        config.Projects[0].Commands.Add(new() { Name = "Lint", Command = "npm run lint" });
        config.Save(_instance, _fs);

        Assert.Equal(["Dev", "Open", "Lint"], InstanceConfig.Load(_instance, _fs).Projects[0].Commands.Select(c => c.Name));
        Assert.Equal("site", ProjectFile.Read(Kept, _fs).File!.Id);
        Assert.Equal("Site", (string?)Entry(InstanceJson)["name"]);
        Assert.Equal(repoFile, _fs.ReadAllText(Path.Combine(Away, ".darg", "project.json")));
        Assert.False(_fs.Exists(Path.Combine(_other, ".darg", "project.json")));

        RepoComesBack();
        Assert.Equal(["Dev", "Open"], InstanceConfig.Load(_instance, _fs).Projects[0].Commands.Select(c => c.Name));
    }

    [Fact]
    public void With_the_first_repo_missing_a_second_repo_here_is_never_read_or_given_a_project_json()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        InstanceConfig.Load(_instance, _fs);
        var stray = new ProjectFile { Id = "site", Name = "From the second repo" };
        stray.Write(Path.Combine(_other, ".darg", "project.json"), _fs);
        RepoGoes();

        var config = InstanceConfig.Load(_instance, _fs);
        Assert.Equal("Site", config.Projects[0].Name);
        config.Save(_instance, _fs);
        Assert.Equal("From the second repo", ProjectFile.Read(Path.Combine(_other, ".darg", "project.json"), _fs).File!.Name);
    }

    [Fact]
    public void With_the_repo_here_the_copy_is_never_read_and_is_replaced_by_the_files_next_read()
    {
        new InstanceConfig { Projects = [Full()] }.Save(_instance, _fs);
        InstanceConfig.Load(_instance, _fs);
        var copy = _fs.ReadAllText(Kept);
        _fs.Delete(ProjectJson);

        var p = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.Empty(p.Commands);
        Assert.Equal(copy, _fs.ReadAllText(Kept));
        new ProjectFile { Id = "site", Name = "Fresh" }.Write(ProjectJson, _fs);
        Assert.Equal("Fresh", InstanceConfig.Load(_instance, _fs).Projects[0].Name);
        Assert.Equal("Fresh", ProjectFile.Read(Kept, _fs).File!.Name);
    }

    [Fact]
    public void A_project_with_no_kept_copy_and_no_repo_here_reads_as_instance_json_has_it()
    {
        var old = Full();
        old.Repos = [Path.Combine(_dir, "nowhere")];
        _fs.WriteAllText(InstanceJson, JsonSerializer.Serialize(new InstanceConfig { Projects = [old] },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var p = InstanceConfig.Load(_instance, _fs).Projects[0];
        Assert.Equal(Json(old), Json(p));
        Assert.False(_fs.Exists(Kept));
    }
}
