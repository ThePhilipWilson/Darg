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
        Assert.Contains("origin remote has no darg branch yet", result.Message);
        Assert.Equal("a note", File.ReadAllText(Path.Combine(repo, ".darg", "notes", "n.md")));
        Assert.Equal("", Status(repo));
    }

    [Theory]
    [InlineData(@"D:\Vault\Code\Proj\tasks", @"…\Proj\tasks")]
    [InlineData(@"D:\Vault\Code\Proj\tasks\", @"…\Proj\tasks")]
    [InlineData("/Users/me/vault/Proj/notes", "…/Proj/notes")]
    [InlineData(@"D:\Proj\tasks", @"D:\Proj\tasks")]
    public void ShortPath_keeps_the_last_two_folders(string path, string shown) =>
        Assert.Equal(shown, DargBranch.ShortPath(path));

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

    // DAR-0009: boards and notes set outside the repo (the vault) come into .darg on the project's first sync

    const string BoardJson = "{\"prefix\":\"VLT\",\"nextId\":3,\"columns\":[{\"id\":\"c1\",\"name\":\"To Do\"},{\"id\":\"c2\",\"name\":\"Done\"}]}\n";

    /// <summary>A vault folder with a board (two cards, one written with CRLF) and a notes wall beside it (a note, an archived
    /// one, wall.json), and an instance whose project points its boards there, leaving the notes at their default.</summary>
    (string Instance, string Repo, string Boards, string Notes) VaultProject(string? notes = null)
    {
        var repo = NewRepo("Repo");
        Put(Path.Combine(repo, ".darg"), "reports/20261201-0400-VLT-0001.md", "---\ncard: VLT-0001\n---\n");
        var vault = Path.Combine(_dir, "vault", "Code", "Proj");
        var boards = Path.Combine(vault, "tasks");
        Put(boards, "Main/board.json", BoardJson);
        Put(boards, "Main/items/VLT-0001 - First card.md", "# VLT-0001: First card\r\n\r\n- **Status:** To Do\r\n\r\n## Description\r\n\r\nWritten in the vault.\r\n");
        Put(boards, "Main/items/VLT-0002 - Second card.md", "# VLT-0002: Second card\n\n- **Status:** Done\n\n## Description\n\nAlso there.\n");
        var wall = notes ?? Path.Combine(vault, "notes");
        Put(wall, "n1.md", "---\ncolumn: Loose\ncreated: 2026-11-30 10:00\n---\nRemember the milk\n");
        Put(wall, "archive/n0.md", "---\ncolumn: Loose\ncreated: 2026-11-01 10:00\n---\nAn old one\n");
        Put(wall, "wall.json", "{\"columns\":[\"Loose\",\"Parked\"]}\n");
        Put(vault, "Proj.md", "the project's doc page, which stays");

        var instance = Path.Combine(_dir, "instance");
        new InstanceConfig
        {
            Projects = [new ProjectConfig { Id = "proj", Name = "Proj", Boards = boards, Notes = notes, Repos = [repo], Docs = Path.Combine(vault, "docs") }],
        }.Save(instance);
        return (instance, repo, boards, wall);
    }

    static Dictionary<string, byte[]> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes);

    static string Cards(string board) =>
        string.Join("\n", BoardStore.Load(DiskFileStore.Instance, board).AllCards.OrderBy(c => c.Id).Select(c => $"{c.Id} {c.Title} {c.Status} {c.Description.Trim()}"));

    static ProjectConfig Proj(string instance) => InstanceConfig.Load(instance).Projects.Single();

    [Fact]
    public void A_vault_board_and_notes_move_into_darg_the_config_points_there_and_the_vault_folder_is_renamed_not_gone()
    {
        var (instance, repo, boards, notes) = VaultProject();
        var boardFiles = Snapshot(boards);
        var noteFiles = Snapshot(notes);
        var cardsBefore = Cards(Path.Combine(boards, "Main"));
        var notesBefore = NoteStore.List(notes, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Select(n => n.Text).ToList();
        Assert.Equal(2, BoardStore.Load(DiskFileStore.Instance, Path.Combine(boards, "Main")).AllCards.Count());
        Assert.Single(notesBefore);

        var result = DargBranch.AttachProject(instance, "proj", TestHome.Folder, machine: Pc);

        Assert.True(result.Ok, result.Message);
        Assert.True(DargBranch.IsAttached(repo));
        var vault = result.Vault!;
        Assert.True(vault.Ok, vault.Message);
        Assert.Equal(boardFiles.Count + noteFiles.Count, vault.Copied);
        Assert.Contains("Moved Proj's boards", result.Message);
        Assert.Contains("Moved Proj's notes", result.Message);

        // every file in .darg with the same bytes
        var darg = Path.Combine(repo, ".darg");
        foreach (var (path, bytes) in boardFiles) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(darg, "tasks", path)));
        foreach (var (path, bytes) in noteFiles) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(darg, "notes", path)));
        Assert.True(File.Exists(Path.Combine(darg, "reports", "20261201-0400-VLT-0001.md"))); // what .darg had stays

        // the config points there, and the board and wall read the same
        var p = Proj(instance);
        Assert.Equal(Path.Combine(darg, "tasks"), Path.GetFullPath(p.Boards!));
        Assert.Equal(Path.Combine(darg, "notes"), Path.GetFullPath(p.NotesFolder()!));
        Assert.Equal(cardsBefore, Cards(Path.Combine(p.Boards!, "Main")));
        Assert.Equal(notesBefore, NoteStore.List(p.NotesFolder()!, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Select(n => n.Text).ToList());

        // the vault's folders renamed, with every file still in them; the rest of the vault untouched
        Assert.False(Directory.Exists(boards));
        Assert.False(Directory.Exists(notes));
        Assert.Equal(boardFiles.Keys.Order(), Snapshot(boards + DargBranch.MovedMark).Keys.Order());
        foreach (var (path, bytes) in boardFiles) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(boards + DargBranch.MovedMark, path)));
        foreach (var (path, bytes) in noteFiles) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(notes + DargBranch.MovedMark, path)));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(boards)!, "Proj.md")));
        Assert.Equal(2, vault.RenamedFolders.Count);

        // committed on the branch; the main checkout sees nothing
        var tracked = Git(repo, "ls-tree", "-r", "--name-only", "darg");
        Assert.Contains("tasks/Main/items/VLT-0001 - First card.md", tracked);
        Assert.Contains("notes/archive/n0.md", tracked);
        Assert.Contains("brought in the boards and notes from outside the repo, 6 files", Git(repo, "log", "-1", "--format=%s", "darg"));
        Assert.Equal("", Status(darg));
        Assert.Equal("", Status(repo));

        // again: nothing left to move
        var again = DargBranch.AttachProject(instance, "proj", TestHome.Folder, machine: Pc);
        Assert.True(again.Ok, again.Message);
        Assert.Equal(0, again.Vault!.Copied + again.Vault.Same + again.Vault.Kept);
        Assert.Equal(Path.Combine(darg, "tasks"), Path.GetFullPath(Proj(instance).Boards!));
    }

    [Fact]
    public void A_vault_card_at_a_path_darg_already_has_keeps_both_and_one_already_the_same_is_dropped()
    {
        var (instance, repo, boards, _) = VaultProject();
        var darg = Path.Combine(repo, ".darg");
        // .darg has its own copy of the board: a differing first card, the same second one (in LF), and a card of its own
        // with an id the vault's board also uses (a different file, so both are simply there)
        Put(darg, "tasks/Main/items/VLT-0001 - First card.md", "# VLT-0001: First card\n\nEdited on the other machine.\n");
        Put(darg, "tasks/Main/items/VLT-0002 - Second card.md", File.ReadAllBytes(Path.Combine(boards, "Main/items/VLT-0002 - Second card.md")));
        Put(darg, "tasks/Main/items/VLT-0002 - Made elsewhere.md", "# VLT-0002: Made elsewhere\n");
        var vaultFirst = File.ReadAllBytes(Path.Combine(boards, "Main/items/VLT-0001 - First card.md"));

        var result = DargBranch.AttachProject(instance, "proj", TestHome.Folder, machine: Pc);

        Assert.True(result.Ok, result.Message);
        Assert.True(result.Vault!.Ok, result.Vault.Message);
        Assert.Equal(1, result.Vault.Kept);
        Assert.Equal(1, result.Vault.Same);
        var items = Path.Combine(darg, "tasks", "Main", "items");
        Assert.Equal("# VLT-0001: First card\n\nEdited on the other machine.\n", File.ReadAllText(Path.Combine(items, "VLT-0001 - First card.md")));
        Assert.Equal(vaultFirst, File.ReadAllBytes(Path.Combine(items, "VLT-0001 - First card.mine.md")));
        Assert.True(File.Exists(Path.Combine(items, "VLT-0002 - Made elsewhere.md")));
        var row = Assert.Single(SyncConflicts.List(darg));
        Assert.Equal("tasks/Main/items/VLT-0001 - First card.md", row.Path);
        Assert.Equal(Pc, row.Mine);
        Assert.Equal(Path.Combine(darg, "tasks"), Path.GetFullPath(Proj(instance).Boards!));
        Assert.True(Directory.Exists(boards + DargBranch.MovedMark));
    }

    [Fact]
    public void A_vault_file_held_open_moves_nothing_and_the_board_still_reads_the_vault()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows refuses to rename a folder with a file open in it
        var (instance, repo, boards, notes) = VaultProject();
        var before = File.ReadAllText(InstanceConfig.FilePath(instance));

        DargAttach result;
        using (new FileStream(Path.Combine(boards, "Main", "board.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = DargBranch.AttachProject(instance, "proj", TestHome.Folder, machine: Pc);

        // .darg went on the branch, the boards didn't move; the notes, a folder of their own, did, and the config says so
        Assert.True(result.Ok, result.Message);
        Assert.False(result.Vault!.Ok);
        Assert.Contains("holds a file in Proj's boards folder", result.Message);
        Assert.True(Directory.Exists(boards));
        Assert.False(Directory.Exists(boards + DargBranch.MovedMark));
        Assert.False(Directory.Exists(Path.Combine(repo, ".darg", "tasks")));
        var p = Proj(instance);
        Assert.Equal(boards, Path.GetFullPath(p.Boards!));
        Assert.Equal(Path.Combine(repo, ".darg", "notes"), Path.GetFullPath(p.NotesFolder()!));
        Assert.NotEqual(before, File.ReadAllText(InstanceConfig.FilePath(instance)));

        // let go, and the boards follow
        var again = DargBranch.MoveVault(instance, "proj", TestHome.Folder, Pc);
        Assert.True(again.Ok, again.Message);
        Assert.Equal(Path.Combine(repo, ".darg", "tasks"), Path.GetFullPath(Proj(instance).Boards!));
        Assert.Equal(Path.Combine(repo, ".darg", "notes"), Path.GetFullPath(Proj(instance).NotesFolder()!));
        Assert.Equal(2, BoardStore.Load(DiskFileStore.Instance, Path.Combine(repo, ".darg", "tasks", "Main")).AllCards.Count());
        Assert.False(Directory.Exists(boards));
        Assert.True(Directory.Exists(notes + DargBranch.MovedMark));
    }

    [Fact]
    public void The_boards_moving_without_their_notes_keeps_the_wall_where_it_is()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (instance, repo, boards, notes) = VaultProject();
        using (new FileStream(Path.Combine(notes, "n1.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.False(DargBranch.AttachProject(instance, "proj", TestHome.Folder, machine: Pc).Vault!.Ok);

        var p = Proj(instance);
        Assert.Equal(Path.Combine(repo, ".darg", "tasks"), Path.GetFullPath(p.Boards!));
        Assert.Equal(notes, Path.GetFullPath(p.NotesFolder()!)); // not the default beside the boards' new place
        Assert.Single(NoteStore.List(p.NotesFolder()!, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
    }

    [Fact]
    public void Carries_on_from_a_vault_folder_renamed_before_a_stop()
    {
        var (instance, repo, boards, _) = VaultProject();
        Assert.True(DargBranch.Attach(repo).Ok);
        Directory.Move(boards, boards + DargBranch.MovedMark); // stopped after the rename, before the copy

        var result = DargBranch.MoveVault(instance, "proj", TestHome.Folder, Pc);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(Path.Combine(repo, ".darg", "tasks"), Path.GetFullPath(Proj(instance).Boards!));
        Assert.Equal(2, BoardStore.Load(DiskFileStore.Instance, Path.Combine(repo, ".darg", "tasks", "Main")).AllCards.Count());
        Assert.True(Directory.Exists(boards + DargBranch.MovedMark));
    }

    [Fact]
    public void Boards_in_a_repo_or_holding_another_projects_folder_stay_where_they_are()
    {
        // notes set inside another project's boards: renaming that folder would take them too
        var shared = Path.Combine(_dir, "vault", "Shared");
        var (instance, repo, boards, _) = VaultProject(notes: Path.Combine(shared, "notes"));
        var config = InstanceConfig.Load(instance);
        var other = NewRepo("Other");
        Put(other, "board/Main/board.json", BoardJson);
        config.Projects[0].Notes = Path.Combine(shared, "notes");
        config.Projects.Add(new ProjectConfig { Id = "other", Name = "Other", Boards = shared, Repos = [Path.Combine(_dir, "nowhere")] });
        // and a third project whose boards are committed in its own repo
        config.Projects.Add(new ProjectConfig { Id = "third", Name = "Third", Boards = Path.Combine(other, "board"), Repos = [other] });
        config.Save(instance);

        var proj = DargBranch.AttachProject(instance, "proj", TestHome.Folder, machine: Pc);
        Assert.True(proj.Ok, proj.Message);
        Assert.False(proj.Vault!.Ok);
        Assert.Contains("Proj's notes stay in", proj.Message);
        Assert.Contains("it is inside Other's boards", proj.Message);
        Assert.True(Directory.Exists(Path.Combine(shared, "notes")));
        Assert.Equal(Path.Combine(repo, ".darg", "tasks"), Path.GetFullPath(Proj(instance, "proj").Boards!)); // its boards still moved
        Assert.False(Directory.Exists(boards));

        var third = DargBranch.AttachProject(instance, "third", TestHome.Folder, machine: Pc);
        Assert.True(third.Ok, third.Message);
        Assert.True(third.Vault!.Ok, third.Vault.Message);
        Assert.Equal(0, third.Vault.Copied);
        Assert.Equal(Path.Combine(other, "board"), Path.GetFullPath(Proj(instance, "third").Boards!));
        Assert.True(File.Exists(Path.Combine(other, "board", "Main", "board.json")));
    }

    static ProjectConfig Proj(string instance, string id) => InstanceConfig.Load(instance).Projects.Single(p => p.Id == id);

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
        // WOR-0408: no bound on the whole test's time. It timed seven process starts (git, and sh for each alias), and under
        // a loaded suite (commit at 89%) those alone took 30 s; nor could a clock see a git left running, since the call
        // returns at its time either way. What's meant is checked instead: the call gave up at its time, and the git it
        // started is gone, which it wouldn't be for another 20 s had it not been killed. (The msys sleep under it can
        // outlive the kill, so only git is looked at.)
        GitRunner.Processes = [];
        GitResult r;
        List<(int Pid, DateTime Start, string[] Args)> processes;
        try
        {
            r = GitRunner.Default.Run(_dir, TimeSpan.FromSeconds(1), "-c", "alias.wait=!sleep 20", "wait");
            processes = GitRunner.Processes;
        }
        finally { GitRunner.Processes = null; }
        Assert.Equal(-1, r.Code);
        Assert.Contains("took over", r.Error);
        Assert.True(r.TimedOut);
        var git = Assert.Single(processes);
        Assert.True(Ended(git.Pid, git.Start, TimeSpan.FromSeconds(10)), "the git past its time is still running");

        // what a push's credential helper reads is set for that call only
        var env = new Dictionary<string, string> { ["GITRUNNER_TEST_VALUE"] = "for this call" };
        var said = GitRunner.Default.RunWith(_dir, GitRunner.DefaultTimeout, env, null, "-c", "alias.say=!echo \"$GITRUNNER_TEST_VALUE\"", "say");
        Assert.True(said.Ok, said.Text);
        Assert.False(said.TimedOut);
        Assert.Equal("for this call", said.Output.Trim());
        Assert.Equal("", GitRunner.Default.Run(_dir, "-c", "alias.say=!echo \"$GITRUNNER_TEST_VALUE\"", "say").Output.Trim());

        var ok = GitRunner.Default.Run(_dir, "--version");
        Assert.True(ok.Ok);
        Assert.StartsWith("git version", ok.Output);
        Assert.Equal("4b825dc642cb6eb9a060e54bf8d69288fbee4904", GitRunner.Default.RunWithInput(NewRepo("Tree"), GitRunner.DefaultTimeout, "", "mktree").Output.Trim());
    }

    static GitResult Run(string cwd, params string[] args) => GitRunner.Default.Run(cwd, args);

    /// <summary>Whether process <paramref name="pid"/>, started at <paramref name="start"/>, has ended (or ends within
    /// <paramref name="within"/>): an id taken by a later process counts as ended.</summary>
    static bool Ended(int pid, DateTime start, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited || p.StartTime != start) return true;
            }
            catch (ArgumentException) { return true; } // no such process now
            catch (InvalidOperationException) { return true; }
            if (clock.Elapsed > within) return false;
            Thread.Sleep(100);
        }
    }

    /// <summary>How long the tests' own git setup may take (WOR-0420): a local clone of a temp bare repo took over
    /// GitRunner's 60 s while other suites saturated the disk. A slow git isn't one Windows refused to start, so
    /// WOR-0395's retry didn't cover it; the limit is only there to stop a hung git holding the run.</summary>
    internal static readonly TimeSpan SetupWait = TimeSpan.FromMinutes(5);

    static string Git(string cwd, params string[] args)
    {
        var r = GitRunner.Default.Run(cwd, SetupWait, args);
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
