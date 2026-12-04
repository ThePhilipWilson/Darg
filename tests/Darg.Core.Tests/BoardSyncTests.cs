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

    IReadOnlyList<CardClash> MacClashes() => BoardSync.FindClashes(Mac.Darg, Fetched, Mac.PathOf("tasks"));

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

        var r = Assert.Single(BoardSync.BeforeMerge(Mac.Darg, Fetched, machine: Mac.Mark));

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

        var r = Assert.Single(BoardSync.BeforeMerge(Mac.Darg, Fetched));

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

        var round = Mac.Round(q => q with { Clashes = theirs => BoardSync.BeforeMerge(Mac.Darg, theirs, machine: Mac.Mark) });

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
        var back = Pc.Round(q => q with { Clashes = theirs => BoardSync.BeforeMerge(Pc.Darg, theirs, machine: Pc.Mark) });
        Assert.Empty(back.Renumbered);
        Assert.NotNull(Pc.Read(Card("WOR-0201", "The Mac's card")));
        Assert.NotNull(Pc.Read(Card("WOR-0200", "The PC's card")));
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
        Assert.Empty(BoardSync.FindClashes(Mac.Darg, "refs/remotes/origin/nothing-here", Mac.PathOf("tasks")));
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

    // ----- WOR-0274: an id the merge itself left on two card files -----

    const string BoardJson = "{\"columns\":[{\"id\":\"c1\",\"name\":\"To Do\"}],\"prefix\":\"WOR\"}";

    static void Dated(TwoMachines.Side side, string id, string title, string created, string extra = "") =>
        side.Write(Card(id, title), $"# {id}: {title}\n\n- **Status:** Backlog\n- **Created:** {created}\n{extra}\n## Description\n\n");

    SyncResult MacRoundAfterMergeOnly() =>
        Mac.Round(q => q with { AfterMerge = before => BoardSync.AfterMerge(Mac.Darg, before, Mac.Mark) });

    [Fact]
    public void After_the_merge_an_id_on_two_card_files_takes_a_new_id_on_the_newer()
    {
        Pc.Write("tasks/Main/board.json", BoardJson);
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);
        // the PC's card, and the Mac's made with the same id by a copy without the clash check (no Clashes here)
        Dated(Pc, "WOR-0300", "The PC's card", "2026-11-01");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        Dated(Mac, "WOR-0300", "The Mac's card", "2026-12-01");
        Dated(Mac, "WOR-0299", "Waits on the PC's", "2026-11-02", "- **Blocked by:** WOR-0300\n");

        var round = MacRoundAfterMergeOnly();

        Assert.Equal(SyncKind.Synced, round.State.Kind);
        var r = Assert.Single(round.Renumbered);
        Assert.Equal(("WOR-0300", "WOR-0301", "The Mac's card"), (r.From, r.To, r.Title));
        Assert.StartsWith("# WOR-0300: The PC's card", Mac.Read(Card("WOR-0300", "The PC's card")));
        Assert.StartsWith("# WOR-0301: The Mac's card", Mac.Read(Card("WOR-0301", "The Mac's card")));
        Assert.Null(Mac.Read(Card("WOR-0300", "The Mac's card")));
        // the older card kept the id, on the same board: what named it still does
        Assert.Contains("- **Blocked by:** WOR-0300", Mac.Read(Card("WOR-0299", "Waits on the PC's")));
        Assert.Empty(CardIndex.Duplicates(CardIndex.Read(Mac.PathOf("tasks"))));
        Assert.Contains("Darg: WOR-0300 renumbered to WOR-0301, two cards had that id after the merge", Mac.Git("log", "--format=%s"));
        Assert.Equal("", Mac.Git("status", "--porcelain").Trim());
        // pushed: the PC's next round brings it in, and nothing more is renumbered
        Assert.NotNull(_m.OnRemote(Card("WOR-0301", "The Mac's card")));
        Assert.Null(_m.OnRemote(Card("WOR-0300", "The Mac's card")));
        var back = Pc.Round(q => q with { AfterMerge = before => BoardSync.AfterMerge(Pc.Darg, before, Pc.Mark) });
        Assert.Empty(back.Renumbered);
        Assert.NotNull(Pc.Read(Card("WOR-0301", "The Mac's card")));
    }

    [Fact]
    public void After_the_merge_a_clash_this_machine_already_had_is_left_for_the_boards_Fix()
    {
        Pc.Write("tasks/Main/board.json", BoardJson);
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);
        Dated(Mac, "WOR-0400", "One", "2026-11-01");
        Mac.Write("tasks/Main/items/copy of one.md", "# WOR-0400: Copy\n\n- **Status:** Backlog\n");
        Commit(Mac);
        Dated(Pc, "WOR-0401", "Something else", "2026-11-03");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);

        var round = MacRoundAfterMergeOnly();

        Assert.Equal(SyncKind.Synced, round.State.Kind);
        Assert.Empty(round.Renumbered);
        Assert.Equal("WOR-0400", Assert.Single(CardIndex.Duplicates(CardIndex.Read(Mac.PathOf("tasks")))).Id);
    }

    [Fact]
    public void After_the_merge_one_card_renamed_two_ways_is_not_two_cards_with_one_id()
    {
        Pc.Write("tasks/Main/board.json", BoardJson);
        Dated(Pc, "WOR-0500", "First title", "2026-11-01");
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        Assert.Equal(SyncKind.Synced, Mac.Round().State.Kind);
        // each machine retitles the same card, so each renames its file
        File.Move(Pc.PathOf(Card("WOR-0500", "First title")), Pc.PathOf(Card("WOR-0500", "The PC's title")));
        Assert.Equal(SyncKind.Synced, Pc.Round().State.Kind);
        File.Move(Mac.PathOf(Card("WOR-0500", "First title")), Mac.PathOf(Card("WOR-0500", "The Mac's title")));

        MacRoundAfterMergeOnly();

        Assert.Empty(CardIndex.Duplicates(CardIndex.Read(Mac.PathOf("tasks"))));
    }

    [Fact]
    public void A_boards_folder_outside_the_repo_is_refused() =>
        Assert.Throws<ArgumentException>(() => BoardSync.FindClashes(Mac.Darg, Fetched, Pc.PathOf("tasks")));
}
