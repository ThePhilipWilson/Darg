using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>Fixtures both ProjectData test files build their legacy layouts with, on whichever store they use.</summary>
internal static class ProjectDataFixtures
{
    public static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Local);

    public static string Legacy(IFileStore files, string instance)
    {
        var old = Path.Combine(instance, "projects", "p");
        foreach (var (rel, text) in new[] { ("artifacts/a1/page.html", "<title>page</title>"), ("reports/r.md", "r"), ("notes/n.md", "n"), ("tasks/Main/board.json", "{}") })
        {
            var file = Path.Combine(old, rel);
            files.CreateDirectory(Path.GetDirectoryName(file)!);
            files.WriteAllText(file, text);
        }
        var config = InstanceConfig.Load(instance, files);
        config.Projects[0].Boards = Path.Combine(old, "tasks").Replace('\\', '/');
        config.Save(instance, files);
        return old;
    }

    public static void OldRecord(IFileStore files, string folder, string id, string? project, string cwd, params string[] args)
    {
        files.CreateDirectory(folder);
        files.WriteAllText(Path.Combine(folder, id + ".json"), System.Text.Json.JsonSerializer.Serialize(
            new { id, name = id, cwd, project, args, updated = ProjectDataFixtures.Now }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
    }
}

public sealed class ProjectDataTests
{
    readonly MemoryFileStore fs = new();
    // AgentStore keeps static per-path state (what it last wrote, deletes in flight), so a test's paths are its own.
    readonly string _dir = Path.GetFullPath("/mem/pdata-" + Guid.NewGuid().ToString("N"));

    (string Instance, string Repo) Setup(bool withRepo = true)
    {
        var instance = Path.Combine(_dir, "inst");
        var repo = Path.Combine(_dir, "repo");
        fs.CreateDirectory(instance);
        fs.CreateDirectory(Path.Combine(repo, ".git"));
        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = withRepo ? [repo] : [Path.Combine(_dir, "nowhere")] }] }.Save(instance, fs);
        return (instance, repo);
    }

    string Migrate(string instance, string? home = null, IAgentStoreProbe? probe = null) => ProjectData.Migrate(instance, home ?? TestHome.Folder, fs, probe);

    List<AgentRecord> List(string folder) => AgentStore.List(folder, files: fs);
    string Agents(string instance, string? home = null) => AgentStore.Folder("p", instance, home ?? TestHome.Folder, fs);
    string Chats(string? project, string instance, string? home = null) => AgentStore.ChatsFolder(project, instance, home ?? TestHome.Folder, fs);

    [Fact]
    public void Migrate_moves_the_old_folder_in_repoints_the_boards_it_made_and_leaves_ones_elsewhere()
    {
        var (instance, repo) = Setup();
        var old = Path.Combine(instance, "projects", "p");
        fs.CreateDirectory(Path.Combine(old, "reports"));
        fs.WriteAllText(Path.Combine(old, "reports", "r.md"), "r");
        fs.CreateDirectory(Path.Combine(old, "tasks", "Main"));
        fs.WriteAllText(Path.Combine(old, "tasks", "Main", "board.json"), "{}");
        fs.CreateDirectory(Path.Combine(old, "notes"));
        fs.WriteAllText(Path.Combine(old, "shown-boards"), "Main");
        var config = InstanceConfig.Load(instance, fs);
        config.Projects[0].Boards = Path.Combine(old, "tasks").Replace('\\', '/');
        config.Projects.Add(new() { Id = "q", Name = "Q", Repos = [repo], Boards = "C:/vault/Tatty" });
        config.Save(instance, fs);

        var said = Migrate(instance);

        Assert.Contains("P (", said);
        Assert.True(fs.Exists(Path.Combine(repo, ".darg", "reports", "r.md")));
        Assert.True(fs.Exists(Path.Combine(repo, ".darg", "tasks", "Main", "board.json")));
        Assert.True(fs.Exists(Path.Combine(repo, ".darg", "shown-boards")));
        Assert.False(fs.DirectoryExists(old));
        var after = InstanceConfig.Load(instance, fs);
        Assert.Equal(Path.Combine(repo, ".darg", "tasks").Replace('\\', '/'), after.Projects[0].Boards);
        Assert.Equal("C:/vault/Tatty", after.Projects[1].Boards);
        Assert.Equal("", Migrate(instance));
    }

    [Fact]
    public void Migrate_repoints_saved_agents_whose_paths_are_tokens()
    {
        var (instance, repo) = Setup();
        var old = ProjectDataFixtures.Legacy(fs, instance);
        var store = Agents(instance);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Cwd = repo, Args = ["--add-dir", Path.Combine(old, "artifacts", "a1"), "--add-dir", Path.Combine(old, "reports")] }, files: fs);
        Assert.Contains("{instance}/projects/p/artifacts/a1", fs.ReadAllText(AgentStore.PathOf(store, "a1")));

        Migrate(instance);

        var saved = Assert.Single(List(store));
        Assert.Equal(Path.Combine(repo, ".darg", "artifacts", "a1"), saved.Args[1]);
        Assert.Equal(Path.Combine(repo, ".darg", "reports"), saved.Args[3]);
    }

    [Fact]
    public void Migrate_keeps_the_home_tokens_of_a_moved_agent_and_a_moved_chat()
    {
        var (instance, _) = Setup();
        var home = Path.Combine(_dir, "home");
        var work = Path.Combine(home, "work");
        ProjectDataFixtures.OldRecord(fs, Path.Combine(instance, "agents", "p"), "a1", "p", work);
        ProjectDataFixtures.OldRecord(fs, Path.Combine(instance, "agents", AgentStore.NoProject), "c1", "p", work);

        Migrate(instance, home);

        var agent = fs.ReadAllText(AgentStore.PathOf(Agents(instance, home), "a1"));
        var chat = fs.ReadAllText(AgentStore.PathOf(Chats("p", instance, home), "c1"));
        Assert.Contains("{home}/work", agent);
        Assert.Contains("{home}/work", chat);
        Assert.DoesNotContain(home.Replace('\\', '/'), agent.Replace("\\\\", "/").Replace('\\', '/'));
    }

    [Fact]
    public void Migrate_removes_bench_even_when_the_chat_folders_are_slow_to_delete()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        AgentStore.Save(bench, new AgentRecord { Id = "s1", Cwd = instance }, files: fs);
        AgentStore.Save(bench, new AgentRecord { Id = "s2", Cwd = instance }, files: fs);
        AgentStore.Flush();
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var probe = new FakeAgentStoreProbe();
        probe.BeforeDelete = p => { if (p.StartsWith(bench, StringComparison.OrdinalIgnoreCase)) { entered.Set(); release.Wait(TimeSpan.FromMinutes(2)); } };
        var migrating = Task.Run(() => Migrate(instance, probe: probe));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromMinutes(2)), "a chat folder's delete began");
            release.Set();
            Assert.True(migrating.Wait(TimeSpan.FromMinutes(2)), "Migrate stopped on the slow chat folder delete");
        }
        finally { release.Set(); probe.Off(); }
        AgentStore.Flush();

        Assert.Equal(["s1", "s2"], List(Chats(null, instance)).Select(r => r.Id).Order());
        Assert.False(fs.DirectoryExists(bench));
    }

    [Fact]
    public void Migrate_deletes_the_old_chat_folders_on_its_own_thread_not_the_pool()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        AgentStore.Save(bench, new AgentRecord { Id = "m1", Cwd = instance }, files: fs);
        AgentStore.Save(bench, new AgentRecord { Id = "k1", Cwd = instance, Updated = ProjectDataFixtures.Now.AddDays(-1) }, files: fs);
        AgentStore.Save(Chats(null, instance), new AgentRecord { Id = "k1", Cwd = instance, Updated = ProjectDataFixtures.Now }, files: fs);
        AgentStore.Flush();
        var threads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var probe = new FakeAgentStoreProbe();
        probe.BeforeDelete = p => { if (p.StartsWith(bench, StringComparison.OrdinalIgnoreCase)) threads.Add(Environment.CurrentManagedThreadId); };
        try { Migrate(instance, probe: probe); }
        finally { probe.Off(); }

        Assert.Equal(2, threads.Count);
        Assert.All(threads, t => Assert.Equal(Environment.CurrentManagedThreadId, t));
        Assert.False(fs.DirectoryExists(bench));
    }

    [Fact]
    public void Migrate_moves_chat_folders_of_no_project_out_of_bench_with_their_pictures_and_leaves_project_chats_in_their_project()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        var pic = Path.Combine(AgentStore.PicturesFolder(bench, "c1"), "shot.png");
        fs.CreateDirectory(Path.GetDirectoryName(pic)!);
        fs.WriteAllText(pic, "png");
        AgentStore.Save(bench, new AgentRecord { Id = "c1", Cwd = instance, Items = [new ItemRecord { Kind = "tool", Images = [pic] }] }, files: fs);
        AgentStore.Save(bench, new AgentRecord { Id = "c2", Project = "p", Cwd = instance }, files: fs);
        AgentStore.Flush();

        Migrate(instance);

        var synced = Chats(null, instance);
        Assert.Equal(Path.Combine(instance, "synced", "chats"), synced);
        var c1 = Assert.Single(List(synced));
        Assert.Equal(Path.Combine(synced, "c1", "previews", "shot.png"), c1.Items.Single().Images!.Single());
        Assert.True(fs.Exists(c1.Items.Single().Images!.Single()));
        Assert.Equal(["c2"], List(Chats("p", instance)).Select(r => r.Id));
        Assert.False(fs.DirectoryExists(bench));
        Assert.Equal("", Migrate(instance));
    }

    [Fact]
    public void A_chat_of_no_project_saved_under_one_home_reads_under_another_with_cwd_and_pictures_resolving()
    {
        var instA = Path.Combine(_dir, "pc", "inst");
        var instB = Path.Combine(_dir, "mac", "inst");
        fs.CreateDirectory(instA);
        fs.CreateDirectory(instB);
        var store = Chats(null, instA);
        var pic = Path.Combine(AgentStore.PicturesFolder(store, "c1"), "shot.png");
        fs.CreateDirectory(Path.GetDirectoryName(pic)!);
        fs.WriteAllText(pic, "png");
        AgentStore.Save(store, new AgentRecord { Id = "c1", Cwd = instA, Items = [new ItemRecord { Kind = "tool", Images = [pic] }] }, files: fs);
        AgentStore.Flush();
        CopyDir(SyncedFolder.Path(instA), SyncedFolder.Path(instB));

        var r = Assert.Single(List(Chats(null, instB)));
        Assert.Equal(instB, r.Cwd);
        var img = r.Items.Single().Images!.Single();
        Assert.Equal(Path.Combine(SyncedFolder.Path(instB), "chats", "c1", "previews", "shot.png"), img);
        Assert.True(fs.Exists(img));
    }

    void CopyDir(string from, string to)
    {
        foreach (var f in fs.Files(from, "*", true)) fs.WriteAllBytes(f.Replace(from, to), fs.ReadAllBytes(f));
    }

    [Fact]
    public void Migrate_moves_saved_agents_and_project_chats_into_their_folders_once()
    {
        var (instance, repo) = Setup();
        var agents = Path.Combine(instance, "agents");
        ProjectDataFixtures.OldRecord(fs, Path.Combine(agents, "p"), "a1", null, Path.Combine(repo, "src"), "--add-dir", Path.Combine(repo, ".darg", "reports"));
        ProjectDataFixtures.OldRecord(fs, Path.Combine(agents, "~bench"), "c1", "p", instance);
        ProjectDataFixtures.OldRecord(fs, Path.Combine(agents, "~bench"), "c2", null, instance);
        ProjectDataFixtures.OldRecord(fs, Path.Combine(agents, "~bench"), "c3", "unlisted", instance);
        fs.WriteAllText(Path.Combine(agents, "~bench", "broken.json"), "{ not json");

        var said = Migrate(instance);

        Assert.Contains("Moved 1 saved agent and 3 Fettle chats", said);
        var agentFile = Path.Combine(repo, ".darg", "agents", "a1", "agent.json");
        var raw = fs.ReadAllText(agentFile);
        Assert.Contains("\"{repo:repo}/src\"", raw);
        Assert.Contains("\"{darg}/reports\"", raw);
        Assert.True(fs.Exists(Path.Combine(repo, ".darg", "chats", "c1", "chat.json")));
        Assert.True(fs.Exists(Path.Combine(instance, "synced", "chats", "c2", "chat.json")), "a chat of no project goes to synced/chats");
        Assert.True(fs.Exists(Path.Combine(instance, "synced", "chats", "c3", "chat.json")), "so does one of a project this instance doesn't list");
        Assert.False(fs.DirectoryExists(Path.Combine(agents, "p")));
        Assert.Equal([Path.Combine(agents, "~bench", "broken.json")], fs.Files(Path.Combine(agents, "~bench")));
        var a1 = Assert.Single(List(Agents(instance)));
        Assert.Equal(Path.Combine(repo, "src"), a1.Cwd);
        Assert.Equal(["c1"], List(Chats("p", instance)).Select(r => r.Id));
        Assert.Equal(["c2", "c3"], List(Chats(null, instance)).Select(r => r.Id).Order());

        var before = fs.ReadAllText(agentFile);
        Assert.Equal("", Migrate(instance));
        Assert.Equal(before, fs.ReadAllText(agentFile));
    }

    [Fact]
    public void An_agent_already_moved_stays_as_it_is_and_its_old_file_goes()
    {
        var (instance, repo) = Setup();
        var store = Agents(instance);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Name = "newer", Cwd = repo, Updated = ProjectDataFixtures.Now.AddHours(1) }, files: fs);
        ProjectDataFixtures.OldRecord(fs, Path.Combine(instance, "agents", "p"), "a1", null, repo);

        Migrate(instance);

        Assert.Equal("newer", Assert.Single(List(store)).Name);
        Assert.False(fs.Exists(Path.Combine(instance, "agents", "p", "a1.json")));
    }

    [Fact]
    public void An_old_file_saved_after_the_move_wins_over_the_moved_one()
    {
        var (instance, repo) = Setup();
        var store = Agents(instance);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Name = "moved", Cwd = repo, Updated = ProjectDataFixtures.Now.AddHours(-1) }, files: fs);
        ProjectDataFixtures.OldRecord(fs, Path.Combine(instance, "agents", "p"), "a1", null, repo);

        Migrate(instance);

        Assert.Equal("a1", Assert.Single(List(store)).Name);
    }

    [Fact]
    public void Agents_of_a_project_with_no_repo_wait_in_its_data_folder_and_go_into_dot_darg_when_it_has_one()
    {
        var (instance, repo) = Setup(withRepo: false);
        ProjectDataFixtures.OldRecord(fs, Path.Combine(instance, "agents", "p"), "a1", null, repo);
        Migrate(instance);
        Assert.True(fs.Exists(Path.Combine(instance, "projects", "p", "agents", "a1", "agent.json")));

        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance, fs);
        Migrate(instance);

        Assert.True(fs.Exists(Path.Combine(repo, ".darg", "agents", "a1", "agent.json")));
        Assert.Equal(repo, Assert.Single(List(Agents(instance))).Cwd);
    }
}
