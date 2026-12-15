using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AUT-0001: a file two machines changed keeps both sides, is recorded in sync/conflicts.json, and settles to one file.</summary>
public class SyncConflictsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "darg-sync-" + Guid.NewGuid().ToString("N")[..8], ".darg");

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_root)!, true); } catch (IOException) { }
    }

    static readonly MachineMark Pc = new("pc-1", "DESKTOP-A", "windows"), Mac = new("mac-1", "STUDIO", "mac");

    const string Card = "tasks/Main/items/WOR-0201 - Title.md";
    const string CardMine = "tasks/Main/items/WOR-0201 - Title.mine.md";

    string FileAt(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
    string Read(string relative) => File.ReadAllText(FileAt(relative));
    void Put(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(relative))!);
        File.WriteAllText(FileAt(relative), text);
    }

    SyncConflict? Clash(string path, string? mine, string? theirs, DateTimeOffset? when = null)
    {
        if (mine is not null) Put(path, "<<<<<<< conflict markers as git leaves them"); // the caller's working copy, overwritten
        return SyncConflicts.Keep(_root, new SyncSides(path, SyncSide.Text(mine, Pc), SyncSide.Text(theirs, Mac)), when);
    }

    [Theory]
    [InlineData(Card, CardMine)]
    [InlineData("notes/Groceries.md", "notes/Groceries.mine.md")]
    [InlineData("tasks/Main/board.json", "tasks/Main/board.mine.json")]
    public void A_file_both_machines_changed_keeps_theirs_in_it_and_mine_beside_it(string path, string beside)
    {
        var row = Clash(path, "the PC's version", "the Mac's version")!;

        Assert.Equal("the Mac's version", Read(path));
        Assert.Equal("the PC's version", Read(beside));
        Assert.Equal(ConflictKind.Edited, row.Kind);
        Assert.Equal([beside], row.MineFiles);

        var recorded = Assert.Single(SyncConflicts.List(_root));
        Assert.Equal(path, recorded.Path);
        Assert.Equal(Mac, recorded.Theirs);
        Assert.Equal(Pc, recorded.Mine);
        Assert.Equal(ConflictKind.Edited, recorded.Kind);
        Assert.True(File.Exists(Path.Combine(_root, "sync", "conflicts.json")));
    }

    [Fact]
    public void Mine_names_go_before_the_extension()
    {
        Assert.Equal("wall.mine.json", SyncConflicts.MineName("wall.json"));
        Assert.Equal("a/b/WOR-0201 - Title.mine.md", SyncConflicts.MineName(@"a\b\WOR-0201 - Title.md"));
        Assert.Equal("shown-boards.mine", SyncConflicts.MineName("shown-boards"));
        Assert.Equal("x.mine.2.md", SyncConflicts.MineName("x.md", 2));
    }

    [Theory]
    [InlineData(Card)]
    [InlineData("tasks/Main/board.json")]
    [InlineData("notes/wall.json")]
    [InlineData("shown-boards")]
    [InlineData("flows/.starters")]
    [InlineData("artifacts/abc/page.html")]
    public void Every_copy_it_names_is_one_the_readers_skip_numbered_or_not(string path)
    {
        Assert.False(MineCopy.Is(path));
        for (var n = 1; n <= 12; n++) Assert.True(MineCopy.Is(SyncConflicts.MineName(path, n)), SyncConflicts.MineName(path, n));
    }

    [Fact]
    public void A_board_shows_one_card_with_two_copies_beside_it()
    {
        var board = BoardStore.CreateBoard(DiskFileStore.Instance, Path.Combine(_root, "tasks"), "Main", prefix: "WOR");
        var card = BoardStore.Create(DiskFileStore.Instance, board, "Keep both sides");
        var path = Path.GetRelativePath(_root, Path.Combine(board, "items", card.File)).Replace('\\', '/');
        var text = File.ReadAllText(FileAt(path));

        SyncConflicts.Keep(_root, new SyncSides(path, SyncSide.Text(text + "\nPC first", Pc), SyncSide.Text(text + "\nMac first", Mac)));
        SyncConflicts.Keep(_root, new SyncSides(path, SyncSide.Text(text + "\nPC second", Pc), SyncSide.Text(text + "\nMac second", Mac)));

        Assert.Equal(3, Directory.GetFiles(Path.Combine(board, "items")).Length);
        Assert.Equal([card.Id], BoardStore.ReadCards(DiskFileStore.Instance, board).Select(c => c.Id));
    }

    [Fact]
    public void A_delete_against_an_edit_keeps_the_edit_whichever_side_deleted()
    {
        var theirsDeleted = Clash(Card, "edited on the PC", null)!;
        Assert.Equal("edited on the PC", Read(Card));
        Assert.Equal(ConflictKind.TheirsDeleted, theirsDeleted.Kind);
        Assert.False(File.Exists(FileAt(CardMine)));

        var note = "notes/Groceries.md";
        var mineDeleted = Clash(note, null, "edited on the Mac")!;
        Assert.Equal("edited on the Mac", Read(note));
        Assert.Equal(ConflictKind.MineDeleted, mineDeleted.Kind);
        Assert.Empty(mineDeleted.MineFiles);

        Assert.Equal([note, Card], SyncConflicts.List(_root).Select(r => r.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_same_content_or_both_deleted_is_no_conflict()
    {
        Assert.Null(Clash(Card, "same", "same"));
        Assert.Equal("same", Read(Card));
        Assert.Null(Clash(Card, null, null));
        Assert.False(File.Exists(FileAt(Card)));
        Assert.Empty(SyncConflicts.List(_root));
    }

    [Fact]
    public void Keep_theirs_settles_to_one_file_with_theirs_in_it()
    {
        Clash(Card, "the PC's version", "the Mac's version");

        Assert.True(SyncConflicts.Settle(_root, Card, SyncKeep.Theirs));

        Assert.Equal("the Mac's version", Read(Card));
        Assert.Equal(["WOR-0201 - Title.md"], Directory.GetFiles(Path.GetDirectoryName(FileAt(Card))!).Select(Path.GetFileName));
        Assert.Empty(SyncConflicts.List(_root));
    }

    [Fact]
    public void Keep_mine_settles_to_one_file_with_mine_in_it()
    {
        Clash(Card, "the PC's version", "the Mac's version");

        Assert.True(SyncConflicts.Settle(_root, Card, SyncKeep.Mine));

        Assert.Equal("the PC's version", Read(Card));
        Assert.Equal(["WOR-0201 - Title.md"], Directory.GetFiles(Path.GetDirectoryName(FileAt(Card))!).Select(Path.GetFileName));
        Assert.Empty(SyncConflicts.List(_root));
    }

    [Fact]
    public void Done_after_a_hand_edit_keeps_the_edit_and_drops_the_copy()
    {
        Clash(Card, "the PC's version", "the Mac's version");
        Put(Card, "a mix of both");

        Assert.True(SyncConflicts.Settle(_root, Card, SyncKeep.Done));

        Assert.Equal("a mix of both", Read(Card));
        Assert.False(File.Exists(FileAt(CardMine)));
        Assert.Empty(SyncConflicts.List(_root));
        Assert.False(SyncConflicts.Settle(_root, Card, SyncKeep.Done)); // nothing left to settle
    }

    [Fact]
    public void Settling_a_delete_against_an_edit_deletes_only_when_the_deleting_side_is_kept()
    {
        Clash(Card, "edited on the PC", null); // the Mac deleted it
        Clash("notes/Groceries.md", null, "edited on the Mac"); // the PC deleted it

        SyncConflicts.Settle(_root, Card, SyncKeep.Theirs);
        SyncConflicts.Settle(_root, "notes/Groceries.md", SyncKeep.Theirs);

        Assert.False(File.Exists(FileAt(Card)));
        Assert.Equal("edited on the Mac", Read("notes/Groceries.md"));
        Assert.Empty(SyncConflicts.List(_root));
    }

    [Fact]
    public void A_second_conflict_before_settling_keeps_every_version()
    {
        Clash(Card, "PC first", "Mac first");
        var row = Clash(Card, "PC second", "Mac second")!;

        Assert.Equal("Mac second", Read(Card));
        Assert.Equal("PC first", Read(CardMine));
        Assert.Equal("PC second", Read("tasks/Main/items/WOR-0201 - Title.mine.2.md"));
        Assert.Single(SyncConflicts.List(_root));

        SyncConflicts.Settle(_root, Card, SyncKeep.Mine); // the newest of mine
        Assert.Equal("PC second", Read(Card));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(FileAt(Card))!));
        Assert.Equal(2, row.MineFiles.Count);
    }

    [Fact]
    public void Keep_mine_with_its_copy_gone_is_refused_and_the_conflict_stays()
    {
        Clash(Card, "the PC's version", "the Mac's version");
        File.Delete(FileAt(CardMine));

        Assert.Throws<InvalidOperationException>(() => SyncConflicts.Settle(_root, Card, SyncKeep.Mine));
        Assert.Equal("the Mac's version", Read(Card));
        Assert.Single(SyncConflicts.List(_root));
    }

    [Fact]
    public void A_path_outside_the_folder_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Clash("../outside.md", "a", "b"));
        Assert.Throws<ArgumentException>(() => SyncConflicts.Settle(_root, "C:/x.md", SyncKeep.Done));
    }

    static readonly DateTimeOffset Earlier = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), Later = Earlier.AddHours(1);

    static SyncConflict Row(string path, DateTimeOffset when, MachineMark mine, MachineMark theirs) =>
        new(path, when, ConflictKind.Edited, theirs, mine, [SyncConflicts.MineName(path)]);

    static string Record(params SyncConflict[] rows) =>
        new System.Text.Json.Nodes.JsonObject
        {
            ["conflicts"] = new System.Text.Json.Nodes.JsonArray(rows.Select(r => (System.Text.Json.Nodes.JsonNode)r.ToJson()).ToArray()),
        }.ToJsonString();

    static List<string> Paths(string json) => Rows(json).Select(r => r.Path).ToList();

    [Fact]
    public void Two_machines_records_merge_by_path()
    {
        var a = Row("tasks/Main/items/A.md", Earlier, Pc, Mac);
        var b = Row("notes/B.md", Earlier, Pc, Mac);
        var c = Row("tasks/Main/board.json", Earlier, Mac, Pc);
        var baseJson = Record(a);
        var onPc = Record(a, b);
        var onMac = Record(a, c);

        Assert.Equal(["notes/B.md", "tasks/Main/board.json", "tasks/Main/items/A.md"], Paths(SyncConflicts.Merge(baseJson, onPc, onMac)));
        Assert.Equal(["notes/B.md", "tasks/Main/board.json", "tasks/Main/items/A.md"], Paths(SyncConflicts.Merge(null, onPc, onMac)));
    }

    [Fact]
    public void A_row_settled_on_one_machine_stays_settled_after_the_merge()
    {
        var a = Row("tasks/Main/items/A.md", Earlier, Pc, Mac);
        var b = Row("notes/B.md", Earlier, Pc, Mac);
        var baseJson = Record(a, b);
        var settledOnMac = Record(b);

        Assert.Equal(["notes/B.md"], Paths(SyncConflicts.Merge(baseJson, baseJson, settledOnMac)));
        Assert.Equal(["notes/B.md"], Paths(SyncConflicts.Merge(baseJson, settledOnMac, baseJson)));
    }

    [Fact]
    public void The_same_path_met_on_both_machines_keeps_the_later_row()
    {
        var onPc = Record(Row("notes/B.md", Later, Pc, Mac) with { MineFiles = ["notes/B.mine.2.md"] });
        var onMac = Record(Row("notes/B.md", Earlier, Mac, Pc));

        foreach (var merged in new[] { SyncConflicts.Merge(null, onPc, onMac), SyncConflicts.Merge(null, onMac, onPc) })
        {
            var row = Assert.Single(Rows(merged));
            Assert.Equal(Later, row.When);
            Assert.Equal(Pc, row.Mine); // the PC met it later
            Assert.Equal(["notes/B.mine.md", "notes/B.mine.2.md"], row.MineFiles); // both machines' copies, so settling deletes each
        }
    }

    static List<SyncConflict> Rows(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), "darg-sync-read-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sync"));
            File.WriteAllText(SyncConflicts.FileIn(root), json);
            return SyncConflicts.List(root);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_conflict_on_the_record_itself_merges_it_and_the_other_files_land_on_the_merge()
    {
        var onMac = Record(Row("notes/FromMac.md", Earlier, Mac, Pc));
        var onPc = Record(Row("notes/FromPc.md", Earlier, Pc, Mac));
        var enc = new UTF8Encoding(false);

        var kept = SyncConflicts.KeepAll(_root,
        [
            new SyncSides(Card, SyncSide.Text("the PC's version", Pc), SyncSide.Text("the Mac's version", Mac)),
            new SyncSides(SyncConflicts.FileName, new SyncSide(enc.GetBytes(onPc), Pc), new SyncSide(enc.GetBytes(onMac), Mac)),
        ]);

        Assert.Single(kept);
        Assert.Equal(["notes/FromMac.md", "notes/FromPc.md", Card],
            SyncConflicts.List(_root).Select(r => r.Path).Order(StringComparer.Ordinal));
    }
}
