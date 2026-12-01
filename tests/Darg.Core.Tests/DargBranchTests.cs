using System.Diagnostics;
using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>DAR-0002: a repo's plain .darg goes onto an orphan darg branch as a linked worktree, and every file it had comes
/// along: played on throwaway repos, a bare remote standing in for GitHub and a second clone for the other machine.</summary>
public sealed class DargBranchTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-branch-").FullName;
    static readonly MachineMark Pc = new("pc-id", "PC", "windows");

    /// <summary>A repo with one commit on main and .darg excluded, as ProjectData leaves one.</summary>
    string NewRepo(string name)
    {
        var repo = Path.Combine(_dir, name);
        Git(_dir, "init", "-q", "-b", "main", repo);
        Identify(repo);
        File.WriteAllText(Path.Combine(repo, "code.txt"), "code");
        Git(repo, "add", "."); Git(repo, "commit", "-q", "-m", "code");
        ProjectData.Exclude(repo);
        return repo;
    }

    static void Identify(string repo)
    {
        Git(repo, "config", "user.name", "t");
        Git(repo, "config", "user.email", "t@example.com");
    }

    static void Put(string root, string relative, string text) => Put(root, relative, Encoding.UTF8.GetBytes(text));

    static void Put(string root, string relative, byte[] bytes)
    {
        var file = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);
    }

    static readonly byte[] Picture = [0x89, 0x50, 0x4E, 0x47, 0, 1, 2, 3, 0, 0xFF];

    /// <summary>A plain .darg as one is today: a board with cards, reports, an artifact with a picture.</summary>
    static Dictionary<string, byte[]> Today() => new()
    {
        ["tasks/Main/board.json"] = Encoding.UTF8.GetBytes("{\"prefix\":\"WOR\"}\n"),
        ["tasks/Main/items/WOR-0001 - First.md"] = Encoding.UTF8.GetBytes("# WOR-0001: First\r\n\r\nWritten on Windows.\r\n"),
        ["tasks/Main/items/WOR-0002 - Second.md"] = Encoding.UTF8.GetBytes("# WOR-0002: Second\n"),
        ["reports/20261201-0400-WOR-0001.md"] = Encoding.UTF8.GetBytes("---\ncard: WOR-0001\n---\n"),
        ["artifacts/abc/page.html"] = Encoding.UTF8.GetBytes("<html></html>"),
        ["artifacts/abc/shot.png"] = Picture,
    };

    static string Status(string dir) => Git(dir, "status", "--porcelain", "--untracked-files=all").Trim();

    [Fact]
    public void A_plain_darg_becomes_a_worktree_on_an_orphan_darg_branch_with_every_file_still_there()
    {
        var repo = NewRepo("Repo");
        var darg = Path.Combine(repo, ".darg");
        foreach (var (path, bytes) in Today()) Put(darg, path, bytes);
        var head = Git(repo, "rev-parse", "HEAD").Trim();

        var result = DargBranch.Attach(repo, machine: Pc, project: "Proj");

        Assert.True(result.Ok, result.Message);
        Assert.True(DargBranch.IsAttached(repo));
        Assert.Equal(Today().Count, result.Moved);
        Assert.Equal(0, result.Kept + result.Same + result.Left);
        foreach (var (path, bytes) in Today()) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(darg, path)));
        Assert.False(Directory.Exists(Path.Combine(repo, DargBranch.Aside)));

        // on the branch, committed, with the attributes; an orphan with no code history
        var tracked = Git(repo, "ls-tree", "-r", "--name-only", "darg").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var path in Today().Keys) Assert.Contains(path, tracked);
        Assert.Contains(".gitattributes", tracked);
        Assert.Equal(DargBranch.Attributes, File.ReadAllText(Path.Combine(darg, ".gitattributes")).Replace("\r\n", "\n"));
        Assert.Contains("brought in this machine's .darg, 6 files", Git(repo, "log", "-1", "--format=%s", "darg"));
        Assert.False(Run(repo, "merge-base", "main", "darg").Ok);
        Assert.Equal("", Status(darg));

        // the main checkout didn't move and sees nothing
        Assert.Equal(head, Git(repo, "rev-parse", "HEAD").Trim());
        Assert.Equal("main", Git(repo, "branch", "--show-current").Trim());
        Assert.Equal("", Status(repo));

        // again, it has nothing to do
        var again = DargBranch.Attach(repo, machine: Pc);
        Assert.True(again.Ok, again.Message);
        Assert.Equal(0, again.Moved + again.Kept + again.Same + again.Left);
        Assert.Equal("", Status(repo));
    }

    [Fact]
    public void A_branch_from_the_remote_and_this_machines_folder_end_as_the_union_with_differing_files_kept_both_sides()
    {
        var remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", remote);
        var seed = NewRepo("seed");
        Git(seed, "remote", "add", "origin", remote);
        Git(seed, "push", "-q", "origin", "main");

        // the Mac attached first and pushed its darg
        var mac = Path.Combine(_dir, "mac");
        Git(_dir, "clone", "-q", remote, mac);
        Identify(mac);
        ProjectData.Exclude(mac);
        var macDarg = Path.Combine(mac, ".darg");
        Put(macDarg, "tasks/Main/items/DAR-0001 - Mac card.md", "# DAR-0001: made on the Mac\n");
        Put(macDarg, "tasks/Main/items/WOR-0001 - First.md", "# WOR-0001: First\n\nWritten on Windows.\n");
        Put(macDarg, "tasks/Main/board.json", "{\"prefix\":\"WOR\",\"nextId\":4}\n");
        Assert.True(DargBranch.Attach(mac).Ok);
        Git(macDarg, "push", "-q", "origin", "darg");
        var macCommit = Git(mac, "rev-parse", "darg").Trim();

        // the PC has its own plain .darg: one card the same (in CRLF), board.json different, its own cards
        var pc = Path.Combine(_dir, "pc");
        Git(_dir, "clone", "-q", remote, pc);
        Identify(pc);
        ProjectData.Exclude(pc);
        var darg = Path.Combine(pc, ".darg");
        Put(darg, "tasks/Main/items/WOR-0001 - First.md", "# WOR-0001: First\r\n\r\nWritten on Windows.\r\n");
        Put(darg, "tasks/Main/board.json", "{\"prefix\":\"WOR\",\"nextId\":9}\n");
        Put(darg, "tasks/Main/items/WOR-0008 - PC card.md", "# WOR-0008: made on the PC\n");
        Put(darg, "reports/r.md", "a report");

        var result = DargBranch.Attach(pc, remote: "origin", machine: Pc, project: "Proj");

        Assert.True(result.Ok, result.Message);
        Assert.Contains("origin's darg", result.Message);
        Assert.Equal((2, 1, 1, 0), (result.Moved, result.Same, result.Kept, result.Left));
        string Read(string p) => File.ReadAllText(Path.Combine(darg, p));
        Assert.Equal("# DAR-0001: made on the Mac\n", Read("tasks/Main/items/DAR-0001 - Mac card.md"));
        Assert.Equal("# WOR-0008: made on the PC\n", Read("tasks/Main/items/WOR-0008 - PC card.md"));
        Assert.Equal("a report", Read("reports/r.md"));
        Assert.Equal("# WOR-0001: First\n\nWritten on Windows.\n", Read("tasks/Main/items/WOR-0001 - First.md").Replace("\r\n", "\n"));
        Assert.False(File.Exists(Path.Combine(darg, SyncConflicts.MineName("tasks/Main/items/WOR-0001 - First.md"))));
        // board.json differed: the branch's in the file, this machine's beside it, the conflict recorded
        Assert.Equal("{\"prefix\":\"WOR\",\"nextId\":4}\n", Read("tasks/Main/board.json").Replace("\r\n", "\n"));
        Assert.Equal("{\"prefix\":\"WOR\",\"nextId\":9}\n", Read("tasks/Main/board.mine.json").Replace("\r\n", "\n"));
        var conflict = Assert.Single(SyncConflicts.List(darg));
        Assert.Equal("tasks/Main/board.json", conflict.Path);
        Assert.Equal(Pc, conflict.Mine);

        // built on the Mac's history, all of it committed, the main checkout untouched
        Assert.True(Run(pc, "merge-base", "--is-ancestor", macCommit, "darg").Ok);
        Assert.Equal("", Status(darg));
        Assert.Equal("", Status(pc));
        Assert.Equal("main", Git(pc, "branch", "--show-current").Trim());
        Assert.False(Directory.Exists(Path.Combine(pc, DargBranch.Aside)));
    }

    [Fact]
    public void A_remote_with_no_darg_branch_gets_a_new_orphan()
    {
        var remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", remote);
        var repo = NewRepo("Repo");
        Git(repo, "remote", "add", "origin", remote);
        Put(Path.Combine(repo, ".darg"), "notes/n.md", "a note");

        var result = DargBranch.Attach(repo, remote: "origin");

        Assert.True(result.Ok, result.Message);
        Assert.Contains("origin has no darg branch yet", result.Message);
        Assert.Equal("a note", File.ReadAllText(Path.Combine(repo, ".darg", "notes", "n.md")));
        Assert.Equal("", Status(repo));
    }

    [Fact]
    public void A_repo_whose_branch_tracks_darg_is_refused_with_the_command_that_fixes_it()
    {
        var repo = NewRepo("Repo");
        var darg = Path.Combine(repo, ".darg");
        Put(darg, "tasks/Main/items/WOR-0001 - First.md", "# WOR-0001\n");
        Put(darg, "reports/r.md", "a report");
        Git(repo, "add", "-f", ".darg/tasks"); Git(repo, "commit", "-q", "-m", "force-added cards");

        var result = DargBranch.Attach(repo, project: "Proj");

        Assert.False(result.Ok);
        Assert.Contains("git rm -r --cached .darg", result.Message);
        Assert.Contains("branch main tracks 1 file under .darg/", result.Message);
        // nothing touched
        Assert.False(DargBranch.IsAttached(repo));
        Assert.False(Run(repo, "rev-parse", "--verify", "--quiet", "refs/heads/darg").Ok);
        Assert.Equal("a report", File.ReadAllText(Path.Combine(darg, "reports", "r.md")));
        Assert.False(Directory.Exists(Path.Combine(repo, DargBranch.Aside)));

        // only staged counts too
        var staged = NewRepo("Staged");
        Put(Path.Combine(staged, ".darg"), "tasks/x.md", "x");
        Git(staged, "add", "-f", ".darg/tasks/x.md");
        Assert.Contains("git rm -r --cached .darg", DargBranch.Attach(staged).Message);
    }

    [Fact]
    public void A_file_held_open_leaves_everything_as_it_was()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows refuses to rename a folder with a file open in it
        var repo = NewRepo("Repo");
        var darg = Path.Combine(repo, ".darg");
        foreach (var (path, bytes) in Today()) Put(darg, path, bytes);
        var exclude = File.ReadAllText(Path.Combine(repo, ".git", "info", "exclude"));

        DargAttach result;
        using (new FileStream(Path.Combine(darg, "reports", "20261201-0400-WOR-0001.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = DargBranch.Attach(repo, project: "Proj");

        Assert.False(result.Ok);
        Assert.Contains("Proj's .darg", result.Message);
        Assert.Contains("nothing was moved", result.Message);
        Assert.False(DargBranch.IsAttached(repo));
        Assert.False(File.Exists(Path.Combine(darg, ".git")));
        Assert.False(Directory.Exists(Path.Combine(repo, DargBranch.Aside)));
        Assert.False(Run(repo, "rev-parse", "--verify", "--quiet", "refs/heads/darg").Ok);
        Assert.Equal(exclude, File.ReadAllText(Path.Combine(repo, ".git", "info", "exclude")));
        Assert.Equal(Today().Count, Directory.EnumerateFiles(darg, "*", SearchOption.AllDirectories).Count());
        foreach (var (path, bytes) in Today()) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(darg, path)));
        Assert.Equal("", Status(repo));

        // let go, and it goes
        Assert.True(DargBranch.Attach(repo).Ok);
        Assert.True(DargBranch.IsAttached(repo));
    }

    [Fact]
    public void Carries_on_from_a_stop_after_the_worktree_was_added()
    {
        var repo = NewRepo("Repo");
        var aside = Path.Combine(repo, DargBranch.Aside);
        Put(aside, "notes/n.md", "a note left aside");
        ProjectData.Exclude(repo, DargBranch.Aside);
        Assert.True(DargBranch.Attach(repo).Ok); // .darg had nothing: the worktree is made, then what was aside comes in

        Assert.Equal("a note left aside", File.ReadAllText(Path.Combine(repo, ".darg", "notes", "n.md")));
        Assert.False(Directory.Exists(aside));
        Assert.Equal("", Status(repo));
    }

    [Fact]
    public void Text_differing_only_in_line_endings_is_the_same_file_but_a_picture_is_compared_byte_for_byte()
    {
        Assert.True(DargBranch.SameContent("a\r\nb\r\n"u8.ToArray(), "a\nb\n"u8.ToArray()));
        Assert.False(DargBranch.SameContent("a\nb\n"u8.ToArray(), "a\nc\n"u8.ToArray()));
        Assert.False(DargBranch.SameContent([0, 13, 10, 1], [0, 10, 1]));
        Assert.True(DargBranch.SameContent(Picture, [.. Picture]));
    }

    [Fact]
    public void Git_runs_past_its_time_are_ended()
    {
        var watch = Stopwatch.StartNew();
        var r = GitRunner.Run(_dir, TimeSpan.FromSeconds(1), "-c", "alias.wait=!sleep 20", "wait");
        Assert.Equal(-1, r.Code);
        Assert.Contains("took over", r.Error);
        Assert.True(r.TimedOut);

        // what a push's credential helper reads is set for that call only
        var env = new Dictionary<string, string> { ["DARG_GIT_RUNNER_TEST"] = "for this call" };
        var said = GitRunner.RunWith(_dir, GitRunner.DefaultTimeout, env, null, "-c", "alias.say=!echo \"$DARG_GIT_RUNNER_TEST\"", "say");
        Assert.True(said.Ok, said.Text);
        Assert.False(said.TimedOut);
        Assert.Equal("for this call", said.Output.Trim());
        Assert.Equal("", GitRunner.Run(_dir, "-c", "alias.say=!echo \"$DARG_GIT_RUNNER_TEST\"", "say").Output.Trim());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");

        var ok = GitRunner.Run(_dir, "--version");
        Assert.True(ok.Ok);
        Assert.StartsWith("git version", ok.Output);
        Assert.Equal("4b825dc642cb6eb9a060e54bf8d69288fbee4904", GitRunner.RunWithInput(NewRepo("Tree"), GitRunner.DefaultTimeout, "", "mktree").Output.Trim());
    }

    static GitResult Run(string cwd, params string[] args) => GitRunner.Run(cwd, args);

    static string Git(string cwd, params string[] args)
    {
        var r = GitRunner.Run(cwd, args);
        if (!r.Ok) throw new InvalidOperationException($"git {string.Join(' ', args)}: {r.Text}");
        return r.Output;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
