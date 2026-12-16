using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>PRO-0008: which of a project's repos aren't on this machine, where a clone goes in its list, and the clone itself.</summary>
public sealed class MissingReposTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "darg-missing-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) System.IO.File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
    }

    string Folder(string rel) => Directory.CreateDirectory(Path.Combine(_dir, rel)).FullName;

    static void Git(string dir, params string[] args)
    {
        var r = GitRunner.Default.Run(dir, args);
        Assert.True(r.Ok, $"git {string.Join(' ', args)}: {r.Text}");
    }

    static ProjectFile Shared(params (string Folder, string? Remote)[] repos) =>
        new() { Id = "p", Repos = repos.Select(r => new ProjectRepo { Folder = r.Folder, Remote = r.Remote }).ToList() };

    [Fact]
    public void A_repo_the_file_lists_that_isnt_here_is_missing_with_its_remote()
    {
        var site = Folder("code/Site");
        var p = new ProjectConfig { Id = "p", Repos = [site] };
        var missing = MissingRepos.Of(p, DiskFileStore.Instance, Shared(("Site", "https://github.com/example-studio/Site.git"), ("Workspace", "https://github.com/example-studio/Workspace.git")));
        var m = Assert.Single(missing);
        Assert.Equal(new MissingRepo("Workspace", "https://github.com/example-studio/Workspace.git"), m);
        Assert.Equal("Not on this machine: Workspace (https://github.com/example-studio/Workspace.git). Clone it from Setup.", MissingRepos.Say(missing));
    }

    [Fact]
    public void A_repo_here_under_another_folder_name_with_the_same_remote_isnt_missing()
    {
        var site = Folder("code/Site");
        var other = Folder("code/ws-clone");
        Git(other, "init", "-q");
        Git(other, "remote", "add", "origin", "git@github.com:example-studio/Workspace.git");
        var p = new ProjectConfig { Id = "p", Repos = [site, other] };
        Assert.Empty(MissingRepos.Of(p, DiskFileStore.Instance, Shared(("Site", null), ("Workspace", "https://github.com/example-studio/Workspace"))));
    }

    [Fact]
    public void A_path_instance_json_lists_that_isnt_there_is_missing_and_a_clone_takes_its_place()
    {
        var site = Folder("code/Site");
        var gone = Path.Combine(_dir, "old/Workspace").Replace('\\', '/');
        var p = new ProjectConfig { Id = "p", Repos = [site, gone, Path.Combine(_dir, "old/Notes")] };
        var file = Shared(("Site", null), ("Workspace", "https://example.com/Workspace.git"));
        var missing = MissingRepos.Of(p, DiskFileStore.Instance, file);
        Assert.Equal([new MissingRepo("Workspace", "https://example.com/Workspace.git", gone), new MissingRepo("Notes", null, p.Repos[2])], missing);
        Assert.Equal([site, "D:/new/Workspace", p.Repos[2]], MissingRepos.Placed(p, file, missing[0], "D:\\new\\Workspace"));
    }

    [Fact]
    public void A_clone_goes_where_the_file_lists_it()
    {
        var b = Folder("code/B");
        var d = Folder("code/D");
        var p = new ProjectConfig { Id = "p", Repos = [b, d] };
        var file = Shared(("A", "u"), ("B", "u"), ("C", "u"), ("D", "u"), ("E", "u"));
        Assert.Equal(["X/A", b, d], MissingRepos.Placed(p, file, new MissingRepo("A", "u"), "X/A"));
        Assert.Equal([b, "X/C", d], MissingRepos.Placed(p, file, new MissingRepo("C", "u"), "X/C"));
        Assert.Equal([b, d, "X/E"], MissingRepos.Placed(p, file, new MissingRepo("E", "u"), "X/E"));
    }

    [Fact]
    public void A_project_json_in_the_first_repo_is_read_for_its_list()
    {
        var site = Folder("code/Site");
        var darg = Folder("code/Site/.darg");
        System.IO.File.WriteAllText(ProjectFile.PathIn(darg), """{ "id": "p", "repos": [ { "folder": "Site" }, { "folder": "Workspace", "remote": "r" } ] }""");
        Assert.Equal([new MissingRepo("Workspace", "r")], MissingRepos.Of(new ProjectConfig { Id = "p", Repos = [site] }, DiskFileStore.Instance));
        // another project's file is not this one's list
        Assert.Empty(MissingRepos.Of(new ProjectConfig { Id = "other", Repos = [site] }, DiskFileStore.Instance));
    }

    [Fact]
    public void Clone_from_a_bare_repo_and_a_failure_leaving_nothing()
    {
        var work = Folder("work");
        Git(work, "init", "-q", "-b", "main");
        System.IO.File.WriteAllText(Path.Combine(work, "README.md"), "hi\n");
        Git(work, "add", ".");
        Git(work, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "first");
        var bare = Path.Combine(_dir, "Workspace.git");
        Git(_dir, "clone", "-q", "--bare", work, bare);
        var into = Folder("into");

        // a remote that isn't there: git's message, and no folder left behind
        var error = Repo.Clone(bare + "-gone", Path.Combine(into, "Gone"), null, TimeSpan.FromMinutes(1), Darg.Core.Git.Adapters.HubClis.Real);
        Assert.NotNull(error);
        Assert.StartsWith("fatal:", error); // git's own reason, its "Cloning into" line left out
        Assert.False(Directory.Exists(Path.Combine(into, "Gone")));

        // a folder already there with something in it is refused and left as it was
        var taken = Folder("into/Taken");
        System.IO.File.WriteAllText(Path.Combine(taken, "mine.txt"), "keep");
        Assert.Contains("already there", Repo.Clone(bare, taken, null, TimeSpan.FromMinutes(1), Darg.Core.Git.Adapters.HubClis.Real));
        Assert.Equal("keep", System.IO.File.ReadAllText(Path.Combine(taken, "mine.txt")));

        // cloned
        Assert.Null(Repo.Clone(bare, Path.Combine(into, "Workspace"), null, TimeSpan.FromMinutes(1), Darg.Core.Git.Adapters.HubClis.Real));
        Assert.True(System.IO.File.Exists(Path.Combine(into, "Workspace", "README.md")));
        Assert.True(Repo.IsGit(Path.Combine(into, "Workspace")));
    }
}
