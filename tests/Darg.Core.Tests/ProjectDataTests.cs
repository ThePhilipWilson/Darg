using Darg.Core.Platform.Adapters;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0144: a project's working files go in .darg in its first repo, ignored by git, and the old data folder is moved in.</summary>
public sealed class ProjectDataTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-pdata-").FullName;
    string Dir(string rel) => Directory.CreateDirectory(Path.Combine(_dir, rel)).FullName;

    (string Instance, string Repo) Setup(bool withRepo = true)
    {
        var instance = Dir("inst");
        var repo = Dir("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = withRepo ? [repo] : [Path.Combine(_dir, "nowhere")] }] }.Save(instance);
        return (instance, repo);
    }

    [Fact]
    public void A_project_with_a_repo_keeps_its_folders_in_dot_darg_and_git_ignores_it()
    {
        var (instance, repo) = Setup();
        Assert.Equal(Path.Combine(repo, ".darg", "reports"), ReportStore.FolderFor("p", instance));
        Assert.Equal(Path.Combine(repo, ".darg", "mistakes", "mistake_log.md"), MistakeLog.PathFor("p", instance));
        Assert.Equal(Path.Combine(repo, ".darg", "artifacts"), ArtifactStore.Folder("p", instance));
        Assert.Equal(Path.Combine(repo, ".darg", "flows"), FlowStore.ProjectFolder("p", instance));
        Assert.Contains(".darg/", File.ReadAllLines(Path.Combine(repo, ".git", "info", "exclude")));
        var file = Path.Combine(ArtifactStore.AgentFolder("p", "a1", instance, DiskFileStore.Instance), "x.html");
        File.WriteAllText(file, "<title>x</title>");
        Assert.Equal(("p", "a1"), ArtifactStore.Owner(file, instance, DiskFileStore.Instance));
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
        Assert.Equal("", ProjectData.Migrate(instance, TestHome.Folder));
        _ = ReportStore.FolderFor("p", instance);
        Assert.Equal("", File.ReadAllText(exclude));
    }

    [Fact]
    public void Migrate_moves_the_old_folder_in_repoints_the_boards_it_made_and_leaves_ones_elsewhere()
    {
        var (instance, repo) = Setup();
        var old = Path.Combine(instance, "projects", "p");
        Directory.CreateDirectory(Path.Combine(old, "reports"));
        File.WriteAllText(Path.Combine(old, "reports", "r.md"), "r");
        Directory.CreateDirectory(Path.Combine(old, "tasks", "Main"));
        File.WriteAllText(Path.Combine(old, "tasks", "Main", "board.json"), "{}");
        Directory.CreateDirectory(Path.Combine(old, "notes"));
        File.WriteAllText(Path.Combine(old, "shown-boards"), "Main");
        var config = InstanceConfig.Load(instance);
        config.Projects[0].Boards = Path.Combine(old, "tasks").Replace('\\', '/');
        config.Projects.Add(new() { Id = "q", Name = "Q", Repos = [repo], Boards = "C:/vault/Tatty" });
        config.Save(instance);

        var said = ProjectData.Migrate(instance, TestHome.Folder);

        Assert.Contains("P (", said);
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "reports", "r.md")));
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "tasks", "Main", "board.json")));
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "shown-boards")));
        Assert.False(Directory.Exists(old));
        var after = InstanceConfig.Load(instance);
        Assert.Equal(Path.Combine(repo, ".darg", "tasks").Replace('\\', '/'), after.Projects[0].Boards);
        Assert.Equal("C:/vault/Tatty", after.Projects[1].Boards);
        Assert.Equal("", ProjectData.Migrate(instance, TestHome.Folder)); // nothing left to move
    }

    /// <summary>The old folder with an artifact, a report, a note and a board in it, the config's board pointing there.</summary>
    static string Legacy(string instance)
    {
        var old = Path.Combine(instance, "projects", "p");
        foreach (var (rel, text) in new[] { ("artifacts/a1/page.html", "<title>page</title>"), ("reports/r.md", "r"), ("notes/n.md", "n"), ("tasks/Main/board.json", "{}") })
        {
            var file = Path.Combine(old, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        var config = InstanceConfig.Load(instance);
        config.Projects[0].Boards = Path.Combine(old, "tasks").Replace('\\', '/');
        config.Save(instance);
        return old;
    }

    [Fact]
    public void Migrate_moves_the_old_folder_onto_another_drive()
    {
        // WOR-0152: the instance is on C: and the repo on D:, where Directory.Move throws; nothing moved, so the
        // project's artifacts, reports and notes vanished from Darg. The test's bin folder is on the repo's drive.
        var instance = Dir("inst");
        var repo = Path.Combine(AppContext.BaseDirectory, "wb-pdata-xvol-" + Guid.NewGuid().ToString("N")[..8]);
        if (string.Equals(Path.GetPathRoot(instance), Path.GetPathRoot(repo), StringComparison.OrdinalIgnoreCase)) return; // one drive here: nothing to show
        try
        {
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance);
            var old = Legacy(instance);

            var said = ProjectData.Migrate(instance, TestHome.Folder);

            Assert.Contains("P (4)", said);
            var page = Path.Combine(repo, ".darg", "artifacts", "a1", "page.html");
            Assert.True(File.Exists(page));
            Assert.Equal("page", Assert.Single(ArtifactStore.List("p", instance, DiskFileStore.Instance)).Title);
            Assert.True(File.Exists(Path.Combine(repo, ".darg", "reports", "r.md")));
            Assert.True(File.Exists(Path.Combine(repo, ".darg", "notes", "n.md")));
            Assert.Equal(Path.Combine(repo, ".darg", "tasks").Replace('\\', '/'), InstanceConfig.Load(instance).Projects[0].Boards);
            Assert.False(Directory.Exists(old));
        }
        finally { try { Directory.Delete(repo, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_file_held_open_stays_behind_and_the_rest_still_move()
    {
        var (instance, repo) = Setup();
        var old = Legacy(instance);
        var held = Path.Combine(old, "artifacts", "a1", "page.html");

        string said;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            said = ProjectData.Migrate(instance, TestHome.Folder);

        Assert.Contains("P (3)", said);
        Assert.True(File.Exists(held));
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "reports", "r.md")));
        Assert.Equal(Path.Combine(repo, ".darg", "tasks").Replace('\\', '/'), InstanceConfig.Load(instance).Projects[0].Boards);

        // the next start takes what was left
        Assert.Contains("P (1)", ProjectData.Migrate(instance, TestHome.Folder));
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "artifacts", "a1", "page.html")));
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void A_board_that_could_not_move_is_still_pointed_at_where_it_is()
    {
        var (instance, repo) = Setup();
        var old = Legacy(instance);
        var board = Path.Combine(old, "tasks", "Main", "board.json");

        using (new FileStream(board, FileMode.Open, FileAccess.Read, FileShare.None))
            ProjectData.Migrate(instance, TestHome.Folder);

        Assert.Equal(Path.Combine(old, "tasks").Replace('\\', '/'), InstanceConfig.Load(instance).Projects[0].Boards);
        Assert.True(File.Exists(board));
    }

    [Fact]
    public void Migrate_repoints_saved_agents_whose_paths_are_tokens()
    {
        var (instance, repo) = Setup();
        var old = Legacy(instance);
        var store = AgentStore.Folder("p", instance, TestHome.Folder);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Cwd = repo, Args = ["--add-dir", Path.Combine(old, "artifacts", "a1"), "--add-dir", Path.Combine(old, "reports")] });
        Assert.Contains("{instance}/projects/p/artifacts/a1", File.ReadAllText(AgentStore.PathOf(store, "a1"))); // AGE-0001

        ProjectData.Migrate(instance, TestHome.Folder);

        var saved = Assert.Single(AgentStore.List(store));
        Assert.Equal(Path.Combine(repo, ".darg", "artifacts", "a1"), saved.Args[1]);
        Assert.Equal(Path.Combine(repo, ".darg", "reports"), saved.Args[3]);
    }

    [Fact] // WOR-0537: the home folder reaches the agent stores Migrate writes, so a moved record keeps its {home} tokens
    public void Migrate_keeps_the_home_tokens_of_a_moved_agent_and_a_moved_chat()
    {
        var (instance, _) = Setup();
        var home = Directory.CreateTempSubdirectory("darg-home-").FullName;
        var work = Path.Combine(home, "work");
        OldRecord(Path.Combine(instance, "agents", "p"), "a1", "p", work);
        OldRecord(Path.Combine(instance, "agents", AgentStore.NoProject), "c1", "p", work);

        ProjectData.Migrate(instance, home);

        var agent = File.ReadAllText(AgentStore.PathOf(AgentStore.Folder("p", instance, home), "a1"));
        var chat = File.ReadAllText(AgentStore.PathOf(AgentStore.ChatsFolder("p", instance, home), "c1"));
        Assert.Contains("{home}/work", agent);
        Assert.Contains("{home}/work", chat);
        Assert.DoesNotContain(home.Replace('\\', '/'), agent.Replace("\\\\", "/").Replace('\\', '/'));
    }
    /// <summary>A saved agent as written before AGE-0003 (and AGE-0001): a flat file of absolute paths.</summary>
    static void OldRecord(string folder, string id, string? project, string cwd, params string[] args)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".json"), System.Text.Json.JsonSerializer.Serialize(
            new { id, name = id, cwd, project, args, updated = DateTime.Now }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
    }

    [Fact] // WOR-0364: a chat's old folder slow to delete (a busy drive); ~bench is removed only once those deletes are done
    // (WOR-0328), so it doesn't stay behind empty
    public void Migrate_removes_bench_even_when_the_chat_folders_are_slow_to_delete()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        AgentStore.Save(bench, new AgentRecord { Id = "s1", Cwd = instance });
        AgentStore.Save(bench, new AgentRecord { Id = "s2", Cwd = instance });
        AgentStore.Flush();
        var slow = UiIo.Wait * 4;
        var probe = new FakeAgentStoreProbe();
        probe.BeforeDelete = p => { if (p.StartsWith(bench, StringComparison.OrdinalIgnoreCase)) Thread.Sleep(slow); };
        try { ProjectData.Migrate(instance, TestHome.Folder, probe); }
        finally { probe.Off(); }

        Assert.Equal(["s1", "s2"], AgentStore.List(AgentStore.ChatsFolder(null, instance, TestHome.Folder)).Select(r => r.Id).Order());
        Assert.False(Directory.Exists(bench));
    }

    [Fact] // WOR-0405: a chat folder's file held open past Delete's ~0.75 s of tries (a virus scan or the indexer on a machine
    // at full CPU): the migration's inline delete tries for a few seconds, so ~bench still goes
    public void Migrate_removes_bench_when_a_chat_folders_file_is_held_a_moment()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        AgentStore.Save(bench, new AgentRecord { Id = "h1", Cwd = instance });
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
        try { ProjectData.Migrate(instance, TestHome.Folder, probe); }
        finally { probe.Off(); releaser?.Join(); }

        Assert.Equal(["h1"], AgentStore.List(AgentStore.ChatsFolder(null, instance, TestHome.Folder)).Select(r => r.Id));
        Assert.False(Directory.Exists(bench));
    }

    [Fact] // WOR-0372: the chat moves deleted their old folders on the pool, which a loaded machine (a full test run beside
    // other suites, 95% commit) didn't give a thread within FlushDeletes' 10 s, so ~bench stayed. Now on Migrate's own thread.
    public void Migrate_deletes_the_old_chat_folders_on_its_own_thread_not_the_pool()
    {
        var (instance, _) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        AgentStore.Save(bench, new AgentRecord { Id = "m1", Cwd = instance }); // moved
        AgentStore.Save(bench, new AgentRecord { Id = "k1", Cwd = instance, Updated = DateTime.Now.AddDays(-1) }); // already there, newer
        AgentStore.Save(AgentStore.ChatsFolder(null, instance, TestHome.Folder), new AgentRecord { Id = "k1", Cwd = instance, Updated = DateTime.Now });
        AgentStore.Flush();
        var threads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var probe = new FakeAgentStoreProbe();
        probe.BeforeDelete = p => { if (p.StartsWith(bench, StringComparison.OrdinalIgnoreCase)) threads.Add(Environment.CurrentManagedThreadId); };
        try { ProjectData.Migrate(instance, TestHome.Folder, probe); }
        finally { probe.Off(); }

        Assert.Equal(2, threads.Count);
        Assert.All(threads, t => Assert.Equal(Environment.CurrentManagedThreadId, t));
        Assert.False(Directory.Exists(bench));
    }

    [Fact]
    public void Migrate_moves_chat_folders_of_no_project_out_of_bench_with_their_pictures_and_leaves_project_chats_in_their_project()
    {
        var (instance, repo) = Setup();
        var bench = AgentStore.LegacyFolder(AgentStore.NoProject, instance);
        var pic = Path.Combine(AgentStore.PicturesFolder(bench, "c1"), "shot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(pic)!);
        File.WriteAllText(pic, "png");
        AgentStore.Save(bench, new AgentRecord { Id = "c1", Cwd = instance, Items = [new ItemRecord { Kind = "tool", Images = [pic] }] });
        AgentStore.Save(bench, new AgentRecord { Id = "c2", Project = "p", Cwd = instance });
        AgentStore.Flush();

        ProjectData.Migrate(instance, TestHome.Folder);

        var synced = AgentStore.ChatsFolder(null, instance, TestHome.Folder);
        Assert.Equal(Path.Combine(instance, "synced", "chats"), synced);
        var c1 = Assert.Single(AgentStore.List(synced));
        Assert.Equal(Path.Combine(synced, "c1", "previews", "shot.png"), c1.Items.Single().Images!.Single());
        Assert.True(File.Exists(c1.Items.Single().Images!.Single()));
        Assert.Equal(["c2"], AgentStore.List(AgentStore.ChatsFolder("p", instance, TestHome.Folder)).Select(r => r.Id));
        Assert.False(Directory.Exists(bench));
        Assert.Equal("", ProjectData.Migrate(instance, TestHome.Folder));
    }

    [Fact]
    public void A_chat_of_no_project_saved_under_one_home_reads_under_another_with_cwd_and_pictures_resolving()
    {
        var a = Path.Combine(Path.GetTempPath(), "darg-per6-" + Guid.NewGuid().ToString("N"));
        var instA = Path.Combine(a, "pc", "inst");
        var instB = Path.Combine(a, "mac", "inst");
        Directory.CreateDirectory(instA);
        Directory.CreateDirectory(instB);
        try
        {
            var store = AgentStore.ChatsFolder(null, instA, TestHome.Folder);
            var pic = Path.Combine(AgentStore.PicturesFolder(store, "c1"), "shot.png");
            Directory.CreateDirectory(Path.GetDirectoryName(pic)!);
            File.WriteAllText(pic, "png");
            AgentStore.Save(store, new AgentRecord { Id = "c1", Cwd = instA, Items = [new ItemRecord { Kind = "tool", Images = [pic] }] });
            AgentStore.Flush();
            // the synced folder travels: copy it to the other machine's instance
            CopyDir(SyncedFolder.Path(instA), SyncedFolder.Path(instB));

            var r = Assert.Single(AgentStore.List(AgentStore.ChatsFolder(null, instB, TestHome.Folder)));
            Assert.Equal(instB, r.Cwd);
            var img = r.Items.Single().Images!.Single();
            Assert.Equal(Path.Combine(SyncedFolder.Path(instB), "chats", "c1", "previews", "shot.png"), img);
            Assert.True(File.Exists(img));
        }
        finally { try { Directory.Delete(a, true); } catch (IOException) { } }
    }

    static void CopyDir(string from, string to)
    {
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(d.Replace(from, to));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, f.Replace(from, to), true);
    }

    [Fact]
    public void Migrate_moves_saved_agents_and_project_chats_into_their_folders_once()
    {
        var (instance, repo) = Setup();
        var agents = Path.Combine(instance, "agents");
        OldRecord(Path.Combine(agents, "p"), "a1", null, Path.Combine(repo, "src"), "--add-dir", Path.Combine(repo, ".darg", "reports"));
        OldRecord(Path.Combine(agents, "~bench"), "c1", "p", instance);
        OldRecord(Path.Combine(agents, "~bench"), "c2", null, instance);
        OldRecord(Path.Combine(agents, "~bench"), "c3", "unlisted", instance);
        File.WriteAllText(Path.Combine(agents, "~bench", "broken.json"), "{ not json");

        var said = ProjectData.Migrate(instance, TestHome.Folder);

        Assert.Contains("Moved 1 saved agent and 3 Fettle chats", said);
        var agentFile = Path.Combine(repo, ".darg", "agents", "a1", "agent.json");
        var raw = File.ReadAllText(agentFile);
        Assert.Contains("\"{repo:repo}/src\"", raw);
        Assert.Contains("\"{darg}/reports\"", raw);
        Assert.True(File.Exists(Path.Combine(repo, ".darg", "chats", "c1", "chat.json")));
        Assert.True(File.Exists(Path.Combine(instance, "synced", "chats", "c2", "chat.json")), "a chat of no project goes to synced/chats");
        Assert.True(File.Exists(Path.Combine(instance, "synced", "chats", "c3", "chat.json")), "so does one of a project this instance doesn't list");
        Assert.False(Directory.Exists(Path.Combine(agents, "p")));
        Assert.Equal([Path.Combine(agents, "~bench", "broken.json")], Directory.GetFiles(Path.Combine(agents, "~bench")));
        var a1 = Assert.Single(AgentStore.List(AgentStore.Folder("p", instance, TestHome.Folder)));
        Assert.Equal(Path.Combine(repo, "src"), a1.Cwd);
        Assert.Equal(["c1"], AgentStore.List(AgentStore.ChatsFolder("p", instance, TestHome.Folder)).Select(r => r.Id));
        Assert.Equal(["c2", "c3"], AgentStore.List(AgentStore.ChatsFolder(null, instance, TestHome.Folder)).Select(r => r.Id).Order());

        var before = File.ReadAllText(agentFile);
        Assert.Equal("", ProjectData.Migrate(instance, TestHome.Folder));
        Assert.Equal(before, File.ReadAllText(agentFile));
    }

    [Fact]
    public void An_agent_already_moved_stays_as_it_is_and_its_old_file_goes()
    {
        var (instance, repo) = Setup();
        var store = AgentStore.Folder("p", instance, TestHome.Folder);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Name = "newer", Cwd = repo, Updated = DateTime.Now.AddHours(1) });
        OldRecord(Path.Combine(instance, "agents", "p"), "a1", null, repo);

        ProjectData.Migrate(instance, TestHome.Folder);

        Assert.Equal("newer", Assert.Single(AgentStore.List(store)).Name);
        Assert.False(File.Exists(Path.Combine(instance, "agents", "p", "a1.json")));
    }

    [Fact]
    public void An_old_file_saved_after_the_move_wins_over_the_moved_one()
    {
        var (instance, repo) = Setup();
        var store = AgentStore.Folder("p", instance, TestHome.Folder);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Name = "moved", Cwd = repo, Updated = DateTime.Now.AddHours(-1) });
        OldRecord(Path.Combine(instance, "agents", "p"), "a1", null, repo); // saved now, by an older copy still running

        ProjectData.Migrate(instance, TestHome.Folder);

        Assert.Equal("a1", Assert.Single(AgentStore.List(store)).Name);
    }

    [Fact]
    public void Agents_of_a_project_with_no_repo_wait_in_its_data_folder_and_go_into_dot_darg_when_it_has_one()
    {
        var (instance, repo) = Setup(withRepo: false);
        OldRecord(Path.Combine(instance, "agents", "p"), "a1", null, repo);
        ProjectData.Migrate(instance, TestHome.Folder);
        Assert.True(File.Exists(Path.Combine(instance, "projects", "p", "agents", "a1", "agent.json")));

        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance);
        ProjectData.Migrate(instance, TestHome.Folder);

        Assert.True(File.Exists(Path.Combine(repo, ".darg", "agents", "a1", "agent.json")));
        Assert.Equal(repo, Assert.Single(AgentStore.List(AgentStore.Folder("p", instance, TestHome.Folder))).Cwd);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
}
