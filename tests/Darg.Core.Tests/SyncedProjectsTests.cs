using System.Text.Json.Nodes;

namespace Darg.Core.Tests;

public class SyncedProjectsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "darg-syncedprojects-" + Guid.NewGuid().ToString("N"));
    string A => Path.Combine(_root, "a", "instance");
    string B => Path.Combine(_root, "b", "instance");

    public SyncedProjectsTests()
    {
        Directory.CreateDirectory(A);
        Directory.CreateDirectory(B);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string Repo(string folder, string? origin)
    {
        Directory.CreateDirectory(folder);
        GitRunner.Default.Run(folder, "init", "-q");
        if (origin is not null) GitRunner.Default.Run(folder, "remote", "add", "origin", origin);
        return folder;
    }

    void Carry(string from, string to)
    {
        Directory.CreateDirectory(SyncedFolder.Path(to));
        File.Copy(SyncedProjects.FilePath(from), SyncedProjects.FilePath(to), true);
    }

    static ProjectConfig Project(string id, string name, string? account, params string[] repos) =>
        new() { Id = id, Name = name, GitHub = account, Repos = [.. repos], Boards = Path.Combine(Path.GetTempPath(), "nowhere", id, "tasks") };

    InstanceConfig MachineA()
    {
        var pc = Path.Combine(_root, "a", "code");
        return new InstanceConfig
        {
            Projects =
            [
                Project("site", "Site", "example-studio",
                    Repo(Path.Combine(pc, "Site"), "https://github.com/example-studio/Site.git"),
                    Repo(Path.Combine(pc, "Workspace"), "git@github.com:example-studio/Workspace.git")),
                Project("alpha", "Alpha", "example-studio",
                    Repo(Path.Combine(pc, "Alpha"), "https://someone:secret-token@github.com/example-studio/Alpha.git")),
                Project("beta", "Beta", null, Repo(Path.Combine(pc, "Beta"), Path.Combine(_root, "bare", "Beta.git"))),
                Project("notes", "Notes", null),
            ],
        };
    }

    [Fact]
    public void A_writes_its_projects_with_remotes_and_no_paths()
    {
        var a = MachineA();

        Assert.True(SyncedProjects.Write(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC"));

        var text = File.ReadAllText(SyncedProjects.FilePath(A));
        Assert.Equal(Path.Combine(A, "synced", "projects.json"), SyncedProjects.FilePath(A));
        Assert.DoesNotContain(_root.Replace("\\", "\\\\"), text);
        Assert.DoesNotContain(Path.GetFileName(_root), text);
        Assert.DoesNotContain("secret-token", text);
        Assert.DoesNotContain("nowhere", text);

        var list = SyncedProjects.Read(A, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!;
        Assert.Equal(["site", "alpha", "beta", "notes"], list.Projects.Select(p => p.Id));
        var site = list.Projects[0];
        Assert.Equal("Site", site.Name);
        Assert.Equal("example-studio", site.Account);
        Assert.Equal(["Site", "Workspace"], site.Repos.Select(r => r.Name));
        Assert.Equal("https://github.com/example-studio/Site.git", site.Repos[0].Remote);
        Assert.Equal("git@github.com:example-studio/Workspace.git", site.Repos[1].Remote);
        Assert.Equal("https://github.com/example-studio/Alpha.git", list.Projects[1].Repos[0].Remote);
        Assert.Null(list.Projects[2].Repos[0].Remote);
        Assert.Empty(list.Projects[3].Repos);

        var written = File.GetLastWriteTimeUtc(SyncedProjects.FilePath(A));
        Assert.False(SyncedProjects.Write(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC"));
        Assert.Equal(written, File.GetLastWriteTimeUtc(SyncedProjects.FilePath(A)));
    }

    [Fact]
    public void B_is_told_which_projects_are_missing_and_which_have_a_repo_missing()
    {
        SyncedProjects.Write(MachineA(), A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC");
        Carry(A, B);

        var mac = Path.Combine(_root, "b", "code");
        var b = new InstanceConfig
        {
            Projects =
            [
                Project("site", "Site", "example-studio",
                    Repo(Path.Combine(mac, "Site"), "https://github.com/example-studio/Site"),
                    Path.Combine(mac, "Workspace")),
                Project("alpha-mac", "Alpha", "example-studio", Repo(Path.Combine(mac, "alpha-game"), "git@github.com:example-studio/Alpha.git")),
            ],
        };

        var here = SyncedProjects.For(SyncedProjects.Read(B, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!, b, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        Assert.Equal(["beta", "notes"], here.Missing.Select(p => p.Id));
        var repo = Assert.Single(here.ReposMissing);
        Assert.Equal("site", repo.Here.Id);
        Assert.Equal("Workspace", repo.Repo.Name);
        Assert.Equal("git@github.com:example-studio/Workspace.git", repo.Repo.Remote);
        Assert.Equal("example-studio", repo.Listed.Account);
        Assert.Empty(here.RemovedElsewhere);
    }

    [Fact]
    public void Removed_here_only_on_A_stays_listed_for_B_and_shows_on_A_as_on_the_other_machine()
    {
        var a = MachineA();
        SyncedProjects.Write(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC");
        Carry(A, B);
        var b = new InstanceConfig { Projects = [Project("alpha", "Alpha", "example-studio"), Project("beta", "Beta", null)] };
        SyncedProjects.Write(b, B, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "Mac");
        Carry(B, A);

        a.Projects.RemoveAll(p => p.Id == "alpha");
        SyncedProjects.Write(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC");
        Carry(A, B);

        var list = SyncedProjects.Read(B, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!;
        Assert.Equal(["site", "alpha", "beta", "notes"], list.Projects.Select(p => p.Id));
        Assert.Empty(list.Removed);
        Assert.Equal("https://github.com/example-studio/Alpha.git", list.Projects[1].Repos.Single().Remote);
        Assert.Equal("", SyncedProjects.DropRemoved(b, B, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.Contains(b.Projects, p => p.Id == "alpha");
        Assert.DoesNotContain(SyncedProjects.For(list, b, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Missing, p => p.Id == "alpha");
        Assert.Contains(SyncedProjects.For(SyncedProjects.Read(A, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!, a, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Missing, p => p.Id == "alpha");
    }

    [Fact]
    public void Removed_everywhere_on_A_leaves_the_list_and_B_takes_it_off_without_writing_it_back()
    {
        var a = MachineA();
        SyncedProjects.Write(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC");
        Carry(A, B);
        var b = new InstanceConfig { Projects = [Project("alpha", "Alpha", "example-studio"), Project("beta", "Beta", null)] };
        b.Save(B, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        a.Projects.RemoveAll(p => p.Id == "alpha");
        SyncedProjects.Write(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, removeEverywhere: ["alpha"], machine: "PC");
        Carry(A, B);

        var list = SyncedProjects.Read(B, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!;
        Assert.DoesNotContain(list.Projects, p => p.Id == "alpha");
        var gone = Assert.Single(list.Removed);
        Assert.Equal(("alpha", "Alpha", "PC"), (gone.Id, gone.Name, gone.By));
        Assert.Equal(["alpha"], SyncedProjects.For(list, b, Darg.Core.Platform.Adapters.DiskFileStore.Instance).RemovedElsewhere.Select(p => p.Id));

        var line = SyncedProjects.DropRemoved(b, B, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal("Took Alpha off this machine: removed everywhere on PC. Its files are as they were.", line);
        Assert.Equal(["beta"], InstanceConfig.Load(B, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Projects.Select(p => p.Id));
        SyncedProjects.Write(new InstanceConfig { Projects = [Project("alpha", "Alpha", null), Project("beta", "Beta", null)] }, B, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "Mac");
        Assert.DoesNotContain(SyncedProjects.Read(B, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!.Projects, p => p.Id == "alpha");

        SyncedProjects.Write(new InstanceConfig { Projects = [Project("beta", "Beta", null), Project("alpha", "Alpha", null)] }, B, Darg.Core.Platform.Adapters.DiskFileStore.Instance, added: ["alpha"], machine: "Mac");
        Carry(B, A);
        var again = SyncedProjects.Read(A, Darg.Core.Platform.Adapters.DiskFileStore.Instance)!;
        Assert.Contains(again.Projects, p => p.Id == "alpha");
        Assert.Empty(again.Removed);
        Assert.Equal("", SyncedProjects.DropRemoved(a, A, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void A_list_that_wont_read_is_left_alone()
    {
        Directory.CreateDirectory(SyncedFolder.Path(A));
        File.WriteAllText(SyncedProjects.FilePath(A), "{ \"projects\": [ half written");

        Assert.Null(SyncedProjects.Read(A, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
        Assert.False(SyncedProjects.Write(MachineA(), A, Darg.Core.Platform.Adapters.DiskFileStore.Instance, machine: "PC"));
        Assert.Equal("{ \"projects\": [ half written", File.ReadAllText(SyncedProjects.FilePath(A)));
    }

    [Fact]
    public void Each_machine_keeps_its_own_tab_order_and_the_others_projects_stay_beside_their_neighbours()
    {
        var old = new ProjectList
        {
            Projects = [Listed("x"), Listed("a"), Listed("y"), Listed("b"), Listed("z")],
        };
        var here = new List<ProjectConfig> { Project("b", "b", null), Project("a", "a", null), Project("c", "c", null) };

        var list = SyncedProjects.Build(old, here, [], [], _ => null, "PC", DateTimeOffset.Now, Darg.Core.Platform.Adapters.DiskFileStore.Instance);

        Assert.Equal(["x", "b", "a", "y", "z", "c"], list.Projects.Select(p => p.Id));

        static SyncedProject Listed(string id) => new() { Id = id, Name = id };
    }

    [Theory]
    [InlineData("D:/bare/r.git", null)]
    [InlineData(@"C:\bare\r.git", null)]
    [InlineData("/Users/me/bare/r.git", null)]
    [InlineData("../r.git", null)]
    [InlineData("file:///D:/r.git", null)]
    [InlineData("https://x:y@github.com/o/r.git", "https://github.com/o/r.git")]
    [InlineData("git@github.com:o/r.git", "git@github.com:o/r.git")]
    public void Only_a_remote_that_works_elsewhere_travels(string url, string? kept) => Assert.Equal(kept, SyncedProjects.Clean(url));
}
