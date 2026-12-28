#pragma warning disable RS0030, SEAM001 // contract test of ProjectData's folders, git exclude and held-file moves on the real disk (DiskFileStore), which are the thing under test
using Darg.Core;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Tests;

public sealed class ProjectDataDiskContractTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-pdata-").FullName;
    static readonly IFileStore Disk = DiskFileStore.Instance;
    string Dir(string rel) => Directory.CreateDirectory(Path.Combine(_dir, rel)).FullName;

    (string Instance, string Repo) Setup(bool withRepo = true)
    {
        var instance = Dir("inst");
        var repo = Dir("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = withRepo ? [repo] : [Path.Combine(_dir, "nowhere")] }] }.Save(instance, Disk);
        return (instance, repo);
    }

    string Migrate(string instance) => ProjectData.Migrate(instance, TestHome.Folder, Disk);

    [Fact]
    public void A_project_with_a_repo_keeps_its_folders_in_dot_darg_and_git_ignores_it()
    {
        var (instance, repo) = Setup();
        Assert.Equal(Path.Combine(repo, ".darg", "reports"), ReportStore.FolderFor("p", instance));
        Assert.Equal(Path.Combine(repo, ".darg", "mistakes", "mistake_log.md"), MistakeLog.PathFor("p", instance));
        Assert.Equal(Path.Combine(repo, ".darg", "artifacts"), ArtifactStore.Folder("p", instance));
        Assert.Equal(Path.Combine(repo, ".darg", "flows"), FlowStore.ProjectFolder("p", instance));
        Assert.Contains(".darg/", File.ReadAllLines(Path.Combine(repo, ".git", "info", "exclude")));
        var file = Path.Combine(ArtifactStore.AgentFolder("p", "a1", instance, Disk), "x.html");
        File.WriteAllText(file, "<title>x</title>");
        Assert.Equal(("p", "a1"), ArtifactStore.Owner(file, instance, Disk));
    }

    [Fact]
    public void A_project_with_no_repo_here_keeps_the_old_folder()
    {
        var (instance, _) = Setup(withRepo: false);
        Assert.Equal(Path.Combine(instance, "projects", "p", "reports"), ReportStore.FolderFor("p", instance));
        Assert.Equal(Path.Combine(instance, "projects", "nope", "reports"), ReportStore.FolderFor("nope", instance));
    }

    [Fact]
    public void A_project_that_opted_in_by_deleting_the_exclude_line_is_not_ignored_again()
    {
        var (instance, repo) = Setup();
        _ = ReportStore.FolderFor("p", instance);
        var exclude = Path.Combine(repo, ".git", "info", "exclude");
        File.WriteAllText(exclude, "");
        Assert.Equal("", Migrate(instance));
        _ = ReportStore.FolderFor("p", instance);
        Assert.Equal("", File.ReadAllText(exclude));
    }

    [Fact]
    public void Migrate_moves_the_old_folder_onto_another_drive()
    {
        var instance = Dir("inst");
        var repo = Path.Combine(AppContext.BaseDirectory, "wb-pdata-xvol-" + Guid.NewGuid().ToString("N")[..8]);
        if (string.Equals(Path.GetPathRoot(instance), Path.GetPathRoot(repo), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance, Disk);
            var old = ProjectDataFixtures.Legacy(Disk, instance);

            var said = Migrate(instance);

            Assert.Contains("P (4)", said);
            var page = Path.Combine(repo, ".darg", "artifacts", "a1", "page.html");
            Assert.True(File.Exists(page));
            Assert.Equal("page", Assert.Single(ArtifactStore.List("p", instance, Disk)).Title);
            Assert.True(File.Exists(Path.Combine(repo, ".darg", "reports", "r.md")));
            Assert.True(File.Exists(Path.Combine(repo, ".darg", "notes", "n.md")));
            Assert.Equal(Path.Combine(repo, ".darg", "tasks").Replace('\\', '/'), InstanceConfig.Load(instance, Disk).Projects[0].Boards);
            Assert.False(Directory.Exists(old));
        }
        finally { try { Directory.Delete(repo, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_file_held_open_stays_behind_and_the_rest_still_move()
    {
        var (instance, repo) = Setup();
        var old = ProjectDataFixtures.Legacy(Disk, instance);
        var held = Path.Combine(old, "artifacts", "a1", "page.html");

        string said;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            said = Migrate(instance);

        Assert.Contains("P (3)", said);
        Assert.True(File.Exists(held));
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "reports", "r.md")));
        Assert.Equal(Path.Combine(repo, ".darg", "tasks").Replace('\\', '/'), InstanceConfig.Load(instance, Disk).Projects[0].Boards);

        Assert.Contains("P (1)", Migrate(instance));
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "artifacts", "a1", "page.html")));
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void A_board_that_could_not_move_is_still_pointed_at_where_it_is()
    {
        var (instance, _) = Setup();
        var old = ProjectDataFixtures.Legacy(Disk, instance);
        var board = Path.Combine(old, "tasks", "Main", "board.json");

        using (new FileStream(board, FileMode.Open, FileAccess.Read, FileShare.None))
            Migrate(instance);

        Assert.Equal(Path.Combine(old, "tasks").Replace('\\', '/'), InstanceConfig.Load(instance, Disk).Projects[0].Boards);
        Assert.True(File.Exists(board));
    }

    [Fact]
    public void Migrate_removes_bench_when_a_chat_folders_file_is_held_a_moment()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        AgentStore.Save(bench, new AgentRecord { Id = "h1", Cwd = instance }, files: Disk);
        AgentStore.Flush();
        var held = Path.Combine(AgentStore.AgentFolder(bench, "h1"), "held.txt");
        File.WriteAllText(held, "x");
        Thread? releaser = null;
        var probe = new FakeAgentStoreProbe();
        probe.BeforeDelete = p =>
        {
            if (!p.StartsWith(bench, StringComparison.OrdinalIgnoreCase) || releaser is not null) return;
            var stream = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None);
            releaser = new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(1)); stream.Dispose(); }) { IsBackground = true };
            releaser.Start();
        };
        try { ProjectData.Migrate(instance, TestHome.Folder, Disk, probe); }
        finally { probe.Off(); releaser?.Join(); }

        Assert.Equal(["h1"], AgentStore.List(AgentStore.ChatsFolder(null, instance, TestHome.Folder), files: Disk).Select(r => r.Id));
        Assert.False(Directory.Exists(bench));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
}
