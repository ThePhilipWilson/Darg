using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0006: between fetch and merge, the cards this machine made that the other machine also numbered, on two
/// clones of a bare remote (<see cref="TwoMachines"/>: the PC pushes, the Mac fetches and looks).</summary>
public sealed class BoardSyncTests : IDisposable
{
    const string Fetched = "refs/remotes/origin/darg";
    readonly TwoMachines _m = new();
    TwoMachines.Side Pc => _m.Pc;
    TwoMachines.Side Mac => _m.Mac;

    public void Dispose() => _m.Dispose();

    static string Card(string id, string title, string board = "Main") => TwoMachines.Side.Card(id, title, board);

    static void Make(TwoMachines.Side side, string id, string title, string board = "Main") =>
        side.Write(Card(id, title, board), $"# {id}: {title}\n\n- **Status:** Backlog\n");

    static void Commit(TwoMachines.Side side, string message = "cards")
    {
        side.Git("add", "-A");
        side.Git("commit", "-q", "-m", message);
    }

    static void Push(TwoMachines.Side side) => side.Git("push", "-q", "origin", "darg:darg");

    static void Fetch(TwoMachines.Side side) => side.Git("fetch", "-q", "origin", "+refs/heads/darg:refs/remotes/origin/darg");

    IReadOnlyList<CardClash> MacClashes() => BoardSync.FindClashes(DiskFileStore.Instance, Mac.Darg, Fetched, Mac.PathOf("tasks"));

    [Fact]
    public void One_card_both_numbered_gets_the_next_id_past_both_sides()
    {
        Make(Pc, "WOR-0200", "The PC's card");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0200", "The Mac's card");
        Commit(Mac);
        Fetch(Mac);
        var head = Mac.Git("rev-parse", "HEAD");
        var status = Mac.Git("status", "--porcelain");

        var clashes = MacClashes();

        var c = Assert.Single(clashes);
        Assert.Equal("WOR-0200", c.Id);
        Assert.Equal("WOR-0201", c.NewId);
        Assert.Equal("The Mac's card", c.Title);
        Assert.Equal(Mac.PathOf(Card("WOR-0200", "The Mac's card")), Assert.Single(c.Files));
        // it only reads: nothing committed, merged or written
        Assert.Equal(head, Mac.Git("rev-parse", "HEAD"));
        Assert.Equal(status, Mac.Git("status", "--porcelain"));
    }

    [Fact]
    public void A_card_not_yet_committed_clashes_too()
    {
        Make(Pc, "WOR-0200", "The PC's card");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0200", "The Mac's card"); // left uncommitted
        Fetch(Mac);

        var c = Assert.Single(MacClashes());
        Assert.Equal(("WOR-0200", "WOR-0201"), (c.Id, c.NewId));
    }

    [Fact]
    public void BeforeMerge_renumbers_the_darg_worktrees_clash_and_commits_it_naming_both_ids()
    {
        Make(Pc, "WOR-0200", "The PC's card");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0200", "The Mac's card");
        Commit(Mac);
        Fetch(Mac);

        var r = Assert.Single(BoardSync.BeforeMerge(DiskFileStore.Instance, Mac.Darg, Fetched, machine: Mac.Mark));

        Assert.Equal(("WOR-0200", "WOR-0201"), (r.From, r.To));
        Assert.NotNull(Mac.Read(Card("WOR-0201", "The Mac's card")));
        Assert.Null(Mac.Read(Card("WOR-0200", "The Mac's card")));
        Assert.Equal("", Mac.Git("status", "--porcelain").Trim()); // all committed
        Assert.StartsWith("Darg: WOR-0200 renumbered to WOR-0201, clash with the other machine's WOR-0200", Mac.LastMessage());
        Assert.Contains("Machine: the Mac (mac-machine, mac)", Mac.LastMessage());
        Assert.Empty(MacClashes()); // nothing left to settle
    }

    [Fact]
    public void BeforeMerge_commits_a_card_not_yet_committed_under_its_new_id()
    {
        Make(Pc, "WOR-0200", "The PC's card");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0200", "The Mac's card"); // never committed
        Fetch(Mac);

        var r = Assert.Single(BoardSync.BeforeMerge(DiskFileStore.Instance, Mac.Darg, Fetched));

        Assert.Equal("WOR-0201", r.To);
        Assert.Equal("", Mac.Git("status", "--porcelain").Trim());
        Assert.Contains(Card("WOR-0201", "The Mac's card"), Mac.Git("ls-files"));
    }

    [Fact]
    public void A_round_renumbers_before_the_merge_and_ends_with_two_cards_and_two_ids()
    {
        Make(Pc, "WOR-0200", "The PC's card");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        Make(Mac, "WOR-0200", "The Mac's card");
        Mac.Write(Card("WOR-0199", "Waits on it"), "# WOR-0199: Waits on it\n\n- **Status:** Backlog\n- **Blocked by:** WOR-0200\n");

        var round = Mac.Round(q => q with { Clashes = theirs => BoardSync.BeforeMerge(DiskFileStore.Instance, Mac.Darg, theirs, machine: Mac.Mark) });

        Assert.Equal(SyncKind.Synced, round.State.Kind);
        var r = Assert.Single(round.Renumbered);
        Assert.Equal(("WOR-0200", "WOR-0201"), (r.From, r.To));
        // both cards, each with its own id, here and on the remote; what pointed at the Mac's card follows it
        Assert.StartsWith("# WOR-0200: The PC's card", Mac.Read(Card("WOR-0200", "The PC's card")));
        Assert.StartsWith("# WOR-0201: The Mac's card", Mac.Read(Card("WOR-0201", "The Mac's card")));
        Assert.Null(Mac.Read(Card("WOR-0200", "The Mac's card")));
        Assert.Contains("- **Blocked by:** WOR-0201", Mac.Read(Card("WOR-0199", "Waits on it")));
        Assert.NotNull(_m.OnRemote(Card("WOR-0200", "The PC's card")));
        Assert.NotNull(_m.OnRemote(Card("WOR-0201", "The Mac's card")));
        Assert.Contains("Darg: WOR-0200 renumbered to WOR-0201, clash with the other machine's WOR-0200", Mac.Git("log", "--format=%s"));
        // and the PC's next round brings the Mac's card in under its new id, with no clash the other way
        var back = Pc.Round(q => q with { Clashes = theirs => BoardSync.BeforeMerge(DiskFileStore.Instance, Pc.Darg, theirs, machine: Pc.Mark) });
        Assert.Empty(back.Renumbered);
        Assert.NotNull(Pc.Read(Card("WOR-0201", "The Mac's card")));
        Assert.NotNull(Pc.Read(Card("WOR-0200", "The PC's card")));
    }

    /// <summary>WOR-0338: when git can't list the commit both sides share (a timeout on a loaded machine; here its tree is
    /// gone), that is no answer: read as "no cards in common" it renumbered a card the remote had from this very machine.
    /// Now nothing is renumbered and the round stops before the merge, saying why.</summary>
    [Fact]
    public void A_shared_commit_git_cant_read_renumbers_nothing_and_stops_the_round()
    {
        Make(Mac, "WOR-0200", "Made on the Mac");
        Commit(Mac);
        Push(Mac);
        Pc.Git("pull", "-q", "origin", "darg");
        var shared = Pc.Git("rev-parse", "HEAD").Trim();
        Mac.Write(Card("WOR-0200", "Made on the Mac"), "# WOR-0200: Made on the Mac\n\n- **Status:** In Progress\n");
        Commit(Mac);
        Push(Mac);
        Make(Pc, "WOR-0201", "Only the PC's");
        Commit(Pc);
        Fetch(Pc);
        // the shared commit's own tree goes from the PC's objects: merge-base still answers, listing that commit fails
        var tree = Pc.Git("rev-parse", shared + "^{tree}").Trim();
        var objects = Path.Combine(Pc.Git("rev-parse", "--path-format=absolute", "--git-common-dir").Trim(), "objects");
        var loose = Path.Combine(objects, tree[..2], tree[2..]);
        Assert.True(File.Exists(loose), "the shared tree is a loose object");
        File.SetAttributes(loose, FileAttributes.Normal);
        File.Delete(loose);
        var head = Pc.Git("rev-parse", "HEAD");

        var e = Assert.Throws<IOException>(() => BoardSync.FindClashes(DiskFileStore.Instance, Pc.Darg, Fetched, Pc.PathOf("tasks")));
        Assert.Contains("no card was renumbered", e.Message);
        var round = Pc.Round(q => q with { Clashes = theirs => BoardSync.BeforeMerge(DiskFileStore.Instance, Pc.Darg, theirs, machine: Pc.Mark) });

        Assert.NotEqual(SyncKind.Synced, round.State.Kind);
        Assert.Empty(round.Renumbered);
        Assert.NotNull(Pc.Read(Card("WOR-0200", "Made on the Mac")));
        Assert.Equal(head, Pc.Git("rev-parse", "HEAD")); // nothing renumbered, committed or merged
    }

    [Fact]
    public void A_card_made_on_one_side_only_is_no_clash()
    {
        Make(Pc, "WOR-0200", "Only the PC's");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0201", "Only the Mac's");
        Commit(Mac);
        Fetch(Mac);

        Assert.Empty(MacClashes());
    }

    [Fact]
    public void The_same_card_pushed_earlier_is_no_clash_even_moved_and_retitled_since()
    {
        Make(Mac, "WOR-0200", "Made on the Mac");
        Commit(Mac);
        Push(Mac);
        Pc.Git("pull", "-q", "origin", "darg");
        // the PC moves it to another board and retitles it; the Mac deletes it
        Pc.Git("rm", "-q", Card("WOR-0200", "Made on the Mac"));
        Make(Pc, "WOR-0200", "Retitled on the PC", "Other");
        Commit(Pc);
        Push(Pc);
        Mac.Write($"tasks/Main/.deleted/WOR-0200 - Made on the Mac.md", "# WOR-0200: Made on the Mac\n");
        Mac.Git("rm", "-q", Card("WOR-0200", "Made on the Mac"));
        Commit(Mac);
        Fetch(Mac);

        Assert.Empty(MacClashes());
    }

    [Fact]
    public void Two_clashes_get_two_different_new_ids()
    {
        Make(Pc, "WOR-0200", "PC one");
        Make(Pc, "WOR-0201", "PC two");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0201", "Mac two");
        Make(Mac, "WOR-0200", "Mac one");
        Commit(Mac);
        Fetch(Mac);

        var clashes = MacClashes();

        Assert.Equal(["WOR-0200", "WOR-0201"], clashes.Select(c => c.Id));
        Assert.Equal(["WOR-0202", "WOR-0203"], clashes.Select(c => c.NewId));
    }

    [Fact]
    public void The_new_id_is_past_the_highest_on_either_side_deleted_and_other_boards_too()
    {
        Make(Pc, "WOR-0200", "PC one");
        Pc.Write("tasks/Main/.deleted/WOR-0207 - Deleted on the PC.md", "# WOR-0207: Deleted on the PC\n");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0200", "Mac one");
        Make(Mac, "WOR-0204", "Mac on another board", "Other");
        Commit(Mac);
        Fetch(Mac);

        Assert.Equal("WOR-0208", Assert.Single(MacClashes()).NewId);

        // and the Mac's own highest wins when it is higher
        Make(Mac, "WOR-0210", "Mac later");
        Assert.Equal("WOR-0211", Assert.Single(MacClashes()).NewId);
    }

    [Fact]
    public void The_fetched_sides_board_json_next_id_is_a_floor()
    {
        Pc.Write("tasks/Wor/board.json", "{ \"prefix\": \"WOR\", \"nextId\": 300 }\n");
        Make(Pc, "WOR-0200", "PC one", "Wor");
        Commit(Pc);
        Push(Pc);
        Make(Mac, "WOR-0200", "Mac one");
        Commit(Mac);
        Fetch(Mac);

        Assert.Equal("WOR-0300", Assert.Single(MacClashes()).NewId);
    }

    [Fact]
    public void A_mine_copy_is_not_a_card()
    {
        Make(Pc, "WOR-0200", "PC one");
        Commit(Pc);
        Push(Pc);
        Mac.Write("tasks/Main/items/WOR-0200 - PC one.mine.md", "# WOR-0200: PC one\n");
        Fetch(Mac);

        Assert.Empty(MacClashes());
    }

    [Fact]
    public void Nothing_fetched_is_no_clash()
    {
        Make(Mac, "WOR-0200", "Mac one");
        Assert.Empty(BoardSync.FindClashes(DiskFileStore.Instance, Mac.Darg, "refs/remotes/origin/nothing-here", Mac.PathOf("tasks")));
    }

    [Fact]
    public void With_no_shared_commit_the_same_file_is_the_same_card()
    {
        Make(Pc, "WOR-0200", "Brought in on both");
        Make(Pc, "WOR-0201", "The PC's own");
        Commit(Pc);
        Push(Pc);
        // the Mac's branch was made apart, with no commit in common
        Mac.Git("checkout", "-q", "--orphan", "apart");
        Mac.Git("rm", "-r", "-q", "--cached", ".");
        foreach (var d in Directory.GetDirectories(Mac.Darg).Where(d => !d.EndsWith(".git"))) Directory.Delete(d, true);
        Make(Mac, "WOR-0200", "Brought in on both");
        Make(Mac, "WOR-0201", "The Mac's own");
        Commit(Mac);
        Fetch(Mac);

        var c = Assert.Single(MacClashes());
        Assert.Equal(("WOR-0201", "WOR-0202"), (c.Id, c.NewId));
    }

    [Fact]
    public void A_boards_folder_outside_the_repo_is_refused() =>
        Assert.Throws<ArgumentException>(() => BoardSync.FindClashes(DiskFileStore.Instance, Mac.Darg, Fetched, Pc.PathOf("tasks")));
}
