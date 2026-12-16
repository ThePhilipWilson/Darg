using Darg.Core;

namespace Darg.Core.Tests;

public sealed class ProjectDetectTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-detect-").FullName;
    string Dir(string rel) => Directory.CreateDirectory(Path.Combine(_dir, rel)).FullName;

    [Fact]
    public void A_repo_with_its_own_boards_and_docs()
    {
        var root = Dir("Delta");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        var board = Dir("Delta/planning/Main");
        File.WriteAllText(Path.Combine(board, "board.json"), "{}");
        Dir("Delta/docs");
        var (p, found) = ProjectDetect.FromFolder(root, [], [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal(("Delta", "delta"), (p.Name, p.Id));
        Assert.Equal([root.Replace('\\', '/')], p.Repos);
        Assert.Equal(Path.Combine(root, "planning").Replace('\\', '/'), p.Boards);
        Assert.Equal(Path.Combine(root, "docs").Replace('\\', '/'), p.Docs);
        Assert.Contains(p.Commands, c => c.Command == "git status");
        Assert.Contains(found, f => f.StartsWith("Boards found"));
    }

    [Fact]
    public void Docs_in_the_vault_beside_the_other_projects_and_a_new_board_in_dargs_data()
    {
        var vaultCode = Dir("vault/Code");
        Dir("vault/Code/Alpha");
        Dir("vault/Code/Night-Market");
        var root = Dir("studio/night-market");
        var data = Dir("data");
        var others = new List<ProjectConfig> { new() { Id = "alpha", Name = "Alpha", Docs = Path.Combine(vaultCode, "Alpha") } };
        var (p, found) = ProjectDetect.FromFolder(root, others, [], data, Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal("Night Market", p.Name);
        Assert.Equal(Path.Combine(vaultCode, "Night-Market").Replace('\\', '/'), p.Docs);
        Assert.True(File.Exists(Path.Combine(data, "projects", "night-market", "tasks", "Main", "board.json")));
        Assert.Empty(p.Repos);
        Assert.Contains(found, f => f.StartsWith("No git repo"));
        Assert.Contains(found, f => f.StartsWith("No boards in the folder"));
    }

    [Fact]
    public void A_repos_own_docs_win_over_the_vaults_and_its_new_board_goes_in_dot_darg_ignored_by_git()
    {
        var vaultCode = Dir("vault/Code");
        Dir("vault/Code/Alpha");
        Dir("vault/Code/Night-Market");
        var root = Dir("studio/night-market");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        Dir("studio/night-market/docs");
        var others = new List<ProjectConfig> { new() { Id = "alpha", Name = "Alpha", Docs = Path.Combine(vaultCode, "Alpha") } };
        var (p, _) = ProjectDetect.FromFolder(root, others, [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal(Path.Combine(root, "docs").Replace('\\', '/'), p.Docs);
        Assert.True(File.Exists(Path.Combine(root, ".darg", "tasks", "Main", "board.json")));
        Assert.Equal(Path.Combine(root, ".darg", "tasks").Replace('\\', '/'), p.Boards);
        Assert.Contains(".darg/", File.ReadAllLines(Path.Combine(root, ".git", "info", "exclude")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "data", "projects")));
    }

    [Fact]
    public void A_studio_folder_holding_several_repos()
    {
        var root = Dir("Studio");
        foreach (var r in new[] { "a", "b" }) Directory.CreateDirectory(Path.Combine(Dir($"Studio/{r}"), ".git"));
        Dir("Studio/notes-not-a-repo");
        var (p, _) = ProjectDetect.FromFolder(root, [], [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal(2, p.Repos.Count);
    }

    [Fact]
    public void Ids_dont_clash()
    {
        var (p, _) = ProjectDetect.FromFolder(Dir("Beta"), [new() { Id = "beta", Name = "Beta" }], [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal("beta-2", p.Id);
    }

    /// <summary>A git repo at <paramref name="rel"/>, with an origin when given.</summary>
    string GitRepo(string rel, string? origin = null)
    {
        var root = Dir(rel);
        var git = Directory.CreateDirectory(Path.Combine(root, ".git")).FullName;
        if (origin is not null) File.WriteAllText(Path.Combine(git, "config"), $"[core]\n\tbare = false\n[remote \"origin\"]\n\turl = {origin}\n");
        return root;
    }

    const string SharedFile = """
        // written on the other machine
        {
          "version": 1, "id": "workbench", "name": "Darg", "color": "#a784e0", "github": "example-studio",
          "commands": [ { "name": "Test", "command": "pwsh -File tools/test.ps1", "cwd": "." }, { "name": "Open", "command": "open .", "os": "mac" } ],
          "commits": { "Darg": "push", "docs": "commit" },
          "preview": { "command": "npm run dev", "cwd": "web", "url": "http://localhost:5173" },
          "features": [ "board", "agents" ],
          "repos": [
            { "folder": "Darg", "remote": "https://github.com/example-studio/Darg.git" },
            { "folder": "Workspace", "remote": "git@github.com:example-studio/Workspace.git" },
            { "folder": "Site", "remote": "https://github.com/example-studio/Site" },
            { "folder": "Art", "remote": "https://github.com/example-studio/Art.git" },
          ],
        }
        """;

    /// <summary>The Darg repo on this machine with the file, Workspace beside it under the same name, Site under another
    /// name (found by its remote, in ssh form), and Art not here.</summary>
    string SharedRepo()
    {
        var darg = GitRepo("code/Darg", "git@github.com:example-studio/Darg.git");
        Dir("code/Darg/.darg/tasks/Main");
        File.WriteAllText(Path.Combine(darg, ".darg", "tasks", "Main", "board.json"), "{}");
        File.WriteAllText(Path.Combine(darg, ".darg", "project.json"), SharedFile);
        GitRepo("code/Workspace");
        GitRepo("code/site-renamed", "git@github.com:example-studio/Site.git");
        GitRepo("code/Unrelated", "https://github.com/example-studio/Unrelated.git");
        return darg;
    }

    [Fact]
    public void A_folder_with_a_project_json_keeps_its_id_and_settings_and_only_works_out_paths()
    {
        var darg = SharedRepo();
        var data = Dir("data");
        var (p, found) = ProjectDetect.FromFolder(darg, [new() { Id = "alpha", Name = "Alpha" }], ["example-studio", "someone"], data, Darg.Core.Git.Adapters.HubClis.Real);

        Assert.Equal(("workbench", "Darg", "#a784e0", "example-studio"), (p.Id, p.Name, p.Color, p.GitHub));
        Assert.Equal(["Test: pwsh -File tools/test.ps1", "Open: open ."], p.Commands.Select(c => $"{c.Name}: {c.Command}"));
        Assert.Equal(".", p.Commands[0].Cwd);
        Assert.Equal("mac", p.Commands[1].Os);
        Assert.Equal(new Dictionary<string, string> { ["Darg"] = "push", ["docs"] = "commit" }, p.Commits);
        Assert.Equal(("npm run dev", "web", "http://localhost:5173"), (p.Preview!.Command, p.Preview.Cwd, p.Preview.Url));
        Assert.Equal(["board", "agents"], p.Features);
        Assert.DoesNotContain(p.Commands, c => c.Command == "git status"); // no detected Git command added to the file's

        // paths: the holder first, Workspace by name, Site by its remote; Art missing; Unrelated not taken
        string Fwd(string rel) => Path.Combine(_dir, rel).Replace('\\', '/');
        Assert.Equal([Fwd("code/Darg"), Fwd("code/Workspace"), Fwd("code/site-renamed")], p.Repos);
        Assert.Equal(Path.Combine(darg, ".darg", "tasks").Replace('\\', '/'), p.Boards);
        Assert.False(Directory.Exists(Path.Combine(data, "projects")));

        Assert.Contains(found, f => f == "Read .darg/project.json: Darg (id workbench), 2 commands, 2 commit rules, a preview, GitHub as example-studio, features: board, agents.");
        Assert.Contains(found, f => f.StartsWith("Repo Site: ") && f.EndsWith("(found by its remote)"));
        Assert.Contains(found, f => f.StartsWith("Not on this machine: Art (https://github.com/example-studio/Art.git)"));
        Assert.DoesNotContain(found, f => f.Contains("Unrelated"));
    }

    [Fact]
    public void Adding_a_folder_whose_project_is_already_here_answers_that_project_and_makes_nothing()
    {
        var darg = SharedRepo();
        var data = Dir("data");
        var (first, _) = ProjectDetect.FromFolder(darg, [], [], data, Darg.Core.Git.Adapters.HubClis.Real);
        var others = new List<ProjectConfig> { new() { Id = "alpha", Name = "Alpha" }, first };

        // the same folder, or a second clone of the repo elsewhere: same id, so it's the project already here
        var clone = GitRepo("elsewhere/Darg");
        Dir("elsewhere/Darg/.darg");
        File.Copy(Path.Combine(darg, ".darg", "project.json"), Path.Combine(clone, ".darg", "project.json"));
        var again = ProjectDetect.FromFolder(clone, others, [], data, Darg.Core.Git.Adapters.HubClis.Real);

        Assert.Same(first, again.Existing);
        Assert.Same(first, again.Project);
        Assert.Equal("This folder's .darg/project.json is Darg (id workbench), already a project here: selected it rather than adding it twice.", Assert.Single(again.Found));
        Assert.False(Directory.Exists(Path.Combine(clone, ".darg", "tasks"))); // no board made for a project not added
        Assert.Equal("workbench", first.Id); // and never renumbered to workbench-2
    }

    [Fact]
    public void A_studio_folder_finds_the_project_json_in_its_repo()
    {
        SharedRepo();
        var (p, found) = ProjectDetect.FromFolder(Path.Combine(_dir, "code"), [], [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal("workbench", p.Id);
        Assert.Equal(Path.Combine(_dir, "code", "Darg").Replace('\\', '/'), p.Repos[0]);
        Assert.Equal(3, p.Repos.Count);
        Assert.Contains(found, f => f.StartsWith("Read .darg/project.json"));
    }

    [Fact]
    public void A_project_json_that_wont_read_is_said_and_the_folder_worked_out_as_before()
    {
        var root = GitRepo("Delta");
        Dir("Delta/.darg");
        File.WriteAllText(Path.Combine(root, ".darg", "project.json"), "{ not json");
        var (p, found) = ProjectDetect.FromFolder(root, [], [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal(("delta", "Delta"), (p.Id, p.Name));
        Assert.Contains(p.Commands, c => c.Command == "git status");
        Assert.Contains(found, f => f.StartsWith("project.json can't be read") && f.EndsWith("worked out from the folder instead."));
    }

    [Fact]
    public void A_project_json_with_no_id_takes_its_name_and_a_free_id()
    {
        var root = GitRepo("night-market");
        Dir("night-market/.darg");
        File.WriteAllText(Path.Combine(root, ".darg", "project.json"), """{ "name": "Beta", "commands": [] }""");
        var (p, found) = ProjectDetect.FromFolder(root, [new() { Id = "beta", Name = "Beta" }], [], Dir("data"), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.Equal(("beta-2", "Beta"), (p.Id, p.Name));
        Assert.Equal([root.Replace('\\', '/')], p.Repos);
        Assert.Contains(found, f => f.StartsWith("Read .darg/project.json: Beta with no id"));
    }

    [Theory]
    [InlineData("Project C", "PC")]
    [InlineData("Alpha", "ALP")]
    [InlineData("night market", "NIG")]
    public void Prefixes(string name, string prefix) => Assert.Equal(prefix, ProjectDetect.Prefix(name));

    public void Dispose() => Directory.Delete(_dir, true);
}
