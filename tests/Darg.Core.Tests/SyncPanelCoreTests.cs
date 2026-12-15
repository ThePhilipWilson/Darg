using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AUT-0007's Core pieces: the side-by-side line diff, a conflict named as the thing it is with both versions read,
/// and the last syncs kept in the instance folder.</summary>
public class SyncPanelCoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-syncpanel-").FullName;
    string Root => Path.Combine(_dir, ".darg");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    static readonly MachineMark Pc = new("pc-1", "DESKTOP-A", "windows"), Mac = new("mac-1", "STUDIO", "mac");

    void Put(string relative, string text)
    {
        var f = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
    }

    SyncConflict Clash(string path, string? mine, string? theirs) =>
        SyncConflicts.Keep(Root, new SyncSides(path, SyncSide.Text(mine, Pc), SyncSide.Text(theirs, Mac)))!;

    // ----- the line diff -----

    [Fact]
    public void Lines_both_share_are_same_and_the_one_that_differs_is_paired()
    {
        var rows = LineDiff.Rows("a\nb\nmac\nc\n", "a\nb\npc\nc\n");
        Assert.Equal([DiffKind.Same, DiffKind.Same, DiffKind.Changed, DiffKind.Same], rows.Select(r => r.Kind));
        Assert.Equal(("mac", "pc"), (rows[2].Left, rows[2].Right));
    }

    [Fact]
    public void A_line_on_one_side_only_has_nothing_beside_it()
    {
        var rows = LineDiff.Rows("a\nb\nc", "a\nnew\nb\nc\nend");
        Assert.Equal([DiffKind.Same, DiffKind.RightOnly, DiffKind.Same, DiffKind.Same, DiffKind.RightOnly], rows.Select(r => r.Kind));
        Assert.Null(rows[1].Left);
        Assert.Equal("new", rows[1].Right);
        Assert.Equal("end", rows[4].Right);
    }

    [Fact]
    public void Line_ends_read_alike_and_a_deleted_side_is_all_one_sided()
    {
        Assert.All(LineDiff.Rows("a\r\nb\r\n", "a\nb\n"), r => Assert.Equal(DiffKind.Same, r.Kind));
        Assert.All(LineDiff.Rows("a\nb", null), r => Assert.Equal(DiffKind.LeftOnly, r.Kind));
        Assert.Empty(LineDiff.Rows(null, ""));
    }

    // ----- naming a conflict, and its versions -----

    [Fact]
    public void A_card_conflict_is_named_by_id_and_title_with_both_versions()
    {
        var path = "tasks/Main/items/WOR-0201 - Rename the wall.md";
        var c = Clash(path, "# WOR-0201: Rename the wall\n\nmine\n", "# WOR-0201: Rename the wall\n\ntheirs\n");
        Assert.Equal("card WOR-0201 Rename the wall", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, c));
        var (theirs, mine) = SyncConflicts.Versions(Root, c);
        Assert.Contains("theirs", theirs);
        Assert.Contains("mine", mine);
    }

    [Fact]
    public void A_card_with_no_heading_is_named_from_its_file()
    {
        var c = Clash("tasks/Main/items/WOR-0202 - Odd one.md", "x", "y");
        Assert.Equal("card WOR-0202 Odd one", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, c));
    }

    [Fact]
    public void A_note_report_and_board_are_named_as_what_they_are()
    {
        var note = Clash("notes/20261201-101010-ab12.md", "---\ncolumn: Loose\n---\nGroceries\nmilk\n", "---\ncolumn: Loose\n---\nGroceries\neggs\n");
        Assert.Equal("note Groceries", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, note));

        var report = Clash("reports/20261201-1010-WOR-0201.md", "---\ncard: WOR-0201\ntitle: Rename the wall\n---\nmine", "---\ncard: WOR-0201\ntitle: Rename the wall\n---\ntheirs");
        Assert.Equal("report on WOR-0201 Rename the wall", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, report));

        var board = Clash("tasks/Main/board.json", "{\"a\":1}", "{\"a\":2}");
        Assert.Equal("board Main's columns", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, board));

        var other = Clash("misc/thing.txt", "a", "b");
        Assert.Equal("misc/thing.txt", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, other));
    }

    [Fact]
    public void A_delete_against_an_edit_reads_the_deleted_side_as_null()
    {
        var path = "tasks/Main/items/WOR-0203 - Gone.md";
        Put(path, "x");
        var mineGone = Clash(path, null, "# WOR-0203: Gone\n\ntheirs\n");
        var (theirs, mine) = SyncConflicts.Versions(Root, mineGone);
        Assert.Contains("theirs", theirs);
        Assert.Null(mine);
        Assert.Equal("card WOR-0203 Gone", SyncConflicts.Describe(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Root, mineGone));
        SyncConflicts.Settle(Root, path, SyncKeep.Theirs);

        var theirsGone = Clash(path, "# WOR-0203: Gone\n\nmine\n", null);
        (theirs, mine) = SyncConflicts.Versions(Root, theirsGone);
        Assert.Null(theirs);
        Assert.Contains("mine", mine);
    }

    // ----- the last syncs -----

    static SyncResult Round(SyncKind kind, string? committed = null, bool pushed = false, IReadOnlyList<string>? pulled = null, int met = 0, string reason = "") =>
        new(new SyncState(kind, DateTimeOffset.Now, Reason: reason), committed, pulled ?? [],
            Enumerable.Range(0, met).Select(i => new SyncConflict($"f{i}", DateTimeOffset.Now, ConflictKind.Edited, null, null, [])).ToList(), pushed);

    [Fact]
    public void A_round_says_what_came_in_and_went_out()
    {
        var e = SyncHistory.Of(Round(SyncKind.Synced, "Darg: 1 card changed", pushed: true,
            pulled: ["tasks/Main/items/A-0001 - x.md", "tasks/Main/items/A-0002 - y.md", "reports/r.md"]));
        Assert.Equal("in: 2 cards, 1 report · out: 1 card changed", e.Line);
        Assert.Equal("offline: Could not resolve host", SyncHistory.Of(Round(SyncKind.Offline, reason: "Could not resolve host")).Line);
        Assert.Contains("not pushed", SyncHistory.Of(Round(SyncKind.Offline, "Darg: 1 new card")).Line);
        Assert.Contains("1 conflict met", SyncHistory.Of(Round(SyncKind.Conflict, met: 1)).Line);
        Assert.Equal("nothing to sync", SyncHistory.Of(Round(SyncKind.Synced)).Line);
    }

    [Fact]
    public void What_came_in_leaves_out_the_conflict_files_the_round_wrote_here()
    {
        var card = "tasks/Main/items/A-0001 - x.md";
        var met = new SyncConflict(card, DateTimeOffset.Now, ConflictKind.Edited, null, null, ["tasks/Main/items/A-0001 - x.mine.md"]);
        var r = new SyncResult(new SyncState(SyncKind.Conflict, DateTimeOffset.Now, Conflicts: 1), "Darg: 1 card changed",
            [card, "tasks/Main/items/A-0001 - x.mine.md", "sync/conflicts.json"], [met], true);
        Assert.Equal("in: 1 card · out: 1 card changed · 1 conflict met, both sides kept", SyncHistory.Of(r).Line);

        // the other machine's conflict record and copy, pulled by a round that met none, are what came in
        var pulled = Round(SyncKind.Synced, pulled: ["sync/conflicts.json", "tasks/Main/items/A-0001 - x.mine.md"]);
        Assert.Equal("in: 1 conflict record, 1 conflict copy", SyncHistory.Of(pulled).Line);
    }

    [Fact]
    public void The_last_50_are_kept_newest_first_and_rounds_that_moved_nothing_fold()
    {
        for (var i = 0; i < 60; i++)
            SyncHistory.Add("proj", SyncHistory.Of(Round(SyncKind.Synced, $"Darg: {i + 1} cards changed", pushed: true)) with { When = DateTimeOffset.Now.AddMinutes(i) }, _dir);
        var list = SyncHistory.Read("proj", _dir);
        Assert.Equal(SyncHistory.Keep, list.Count);
        Assert.Equal("out: 60 cards changed", list[0].Line);
        Assert.True(File.Exists(SyncHistory.FileFor("proj", _dir)));

        // three idle timer rounds are one entry; a different ending starts another
        for (var i = 0; i < 3; i++) SyncHistory.Add("proj", SyncHistory.Of(Round(SyncKind.Synced)) with { When = DateTimeOffset.Now.AddMinutes(61 + i) }, _dir);
        list = SyncHistory.Read("proj", _dir);
        Assert.Equal(3, list[0].Times);
        Assert.StartsWith("nothing to sync · 3 rounds alike since ", list[0].Line);
        SyncHistory.Add("proj", SyncHistory.Of(Round(SyncKind.Offline, reason: "down")) with { When = DateTimeOffset.Now.AddMinutes(70) }, _dir);
        list = SyncHistory.Read("proj", _dir);
        Assert.Equal(1, list[0].Times);
        Assert.Equal(3, list[1].Times);
        Assert.Empty(SyncHistory.Read("other", _dir));
    }
}
