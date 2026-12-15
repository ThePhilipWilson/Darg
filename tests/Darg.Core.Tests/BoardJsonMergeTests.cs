using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0005: board.json merged three ways when two machines both changed it between syncs.</summary>
public sealed class BoardJsonMergeTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("wb-boardmerge-").FullName;

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    const string Base = """
        {"columns":[{"id":"c1","name":"To Do"},{"id":"c2","name":"In Progress"},{"id":"c3","name":"QA"},{"id":"c4","name":"Done"}],
         "prefix":"T","version":1,"nextId":5}
        """;

    static string With(string json, Action<JsonObject> change)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        change(o);
        return o.ToJsonString();
    }

    static JsonArray Cols(JsonObject o) => (JsonArray)o["columns"]!;
    static void Rename(JsonObject o, string id, string name) => Cols(o).OfType<JsonObject>().First(c => (string?)c["id"] == id)["name"] = name;
    static void Remove(JsonObject o, string id) => Cols(o).Remove(Cols(o).OfType<JsonObject>().First(c => (string?)c["id"] == id));
    static void Add(JsonObject o, string id, string name, int? at = null)
    {
        var col = new JsonObject { ["id"] = id, ["name"] = name };
        if (at is { } i) Cols(o).Insert(i, col); else Cols(o).Add(col);
    }

    static string Names(BoardJsonMergeResult r) => string.Join(", ", r.Columns.Select(c => $"{c.Id}:{c.Name}"));
    static JsonObject Json(BoardJsonMergeResult r) => JsonNode.Parse(r.Json)!.AsObject();

    [Fact]
    public void A_column_added_on_each_side_keeps_both_where_they_were_put()
    {
        var ours = With(Base, o => Add(o, "c5", "Design", at: 1));
        var theirs = With(Base, o => Add(o, "c6", "Blocked"));
        var r = BoardJsonMerge.Merge(Base, ours, theirs);
        Assert.Equal("c1:To Do, c5:Design, c2:In Progress, c3:QA, c4:Done, c6:Blocked", Names(r));
        Assert.Empty(r.Renamed);
        Assert.Empty(r.Removed);
        Assert.Empty(r.Notes);
        Assert.Equal("T", (string?)Json(r)["prefix"]);
    }

    [Fact]
    public void Both_adding_a_column_as_the_same_id_keeps_both_with_this_machines_moved_to_a_free_id()
    {
        var ours = With(Base, o => { Add(o, "c5", "Design"); o["minimized"] = new JsonArray("c5"); });
        var theirs = With(Base, o => Add(o, "c5", "Blocked"));
        var r = BoardJsonMerge.Merge(Base, ours, theirs);
        Assert.Equal("c1:To Do, c2:In Progress, c3:QA, c4:Done, c6:Design, c5:Blocked", Names(r));
        Assert.Equal(["c6"], Json(r)["minimized"]!.AsArray().Select(x => (string?)x));
        Assert.Contains(r.Notes, n => n.Contains("Design is now c6"));
    }

    [Fact]
    public void Both_adding_a_column_of_one_name_make_one_column()
    {
        var ours = With(Base, o => Add(o, "c5", "Design"));
        var theirs = With(Base, o => { Add(o, "c5", "Blocked"); Add(o, "c6", "design"); });
        var r = BoardJsonMerge.Merge(Base, ours, theirs);
        Assert.Equal("c1:To Do, c2:In Progress, c3:QA, c4:Done, c5:Blocked, c6:design", Names(r));
    }

    [Fact]
    public void A_column_renamed_on_one_side_and_removed_on_the_other_is_removed()
    {
        var ours = With(Base, o => Rename(o, "c3", "Review"));
        var theirs = With(Base, o => Remove(o, "c3"));
        foreach (var r in new[] { BoardJsonMerge.Merge(Base, ours, theirs), BoardJsonMerge.Merge(Base, theirs, ours) })
        {
            Assert.Equal("c1:To Do, c2:In Progress, c4:Done", Names(r));
            var gone = Assert.Single(r.Removed);
            Assert.Equal("c3", gone.Id);
            Assert.Equal(["QA", "Review"], gone.OldNames.Order());
            Assert.Contains(r.Notes, n => n.Contains("renamed to Review") && n.Contains("removed"));
        }
    }

    [Fact]
    public void A_rename_on_one_side_wins()
    {
        var ours = With(Base, o => Rename(o, "c2", "Doing"));
        var r = BoardJsonMerge.Merge(Base, ours, Base);
        Assert.Equal("c1:To Do, c2:Doing, c3:QA, c4:Done", Names(r));
        var renamed = Assert.Single(r.Renamed);
        Assert.Equal(("c2", "Doing"), (renamed.Id, renamed.Name));
        Assert.Equal(["In Progress"], renamed.OldNames);
        Assert.Empty(r.Notes);
    }

    [Fact]
    public void The_same_column_renamed_differently_on_both_takes_theirs_and_says_so()
    {
        var ours = With(Base, o => Rename(o, "c3", "Review"));
        var theirs = With(Base, o => Rename(o, "c3", "Testing"));
        var r = BoardJsonMerge.Merge(Base, ours, theirs);
        Assert.Equal("c1:To Do, c2:In Progress, c3:Testing, c4:Done", Names(r));
        var renamed = Assert.Single(r.Renamed);
        Assert.Equal(["QA", "Review"], renamed.OldNames.Order());
        var note = Assert.Single(r.Notes);
        Assert.Contains("Review on this machine", note);
        Assert.Contains("kept Testing", note);
    }

    [Fact]
    public void A_rename_onto_a_name_the_other_machine_added_gives_way()
    {
        var ours = With(Base, o => Rename(o, "c2", "Blocked"));
        var theirs = With(Base, o => Add(o, "c5", "Blocked"));
        var r = BoardJsonMerge.Merge(Base, ours, theirs);
        Assert.Equal("c1:To Do, c2:In Progress, c3:QA, c4:Done, c5:Blocked", Names(r));
        Assert.Single(r.Notes);
    }

    [Fact]
    public void Folded_lists_changed_on_both_keep_each_sides_change()
    {
        var b = With(Base, o => o["minimized"] = new JsonArray("backlog", "c4"));
        var ours = With(b, o => o["minimized"] = new JsonArray("backlog", "c4", "c1")); // folds To Do
        var theirs = With(b, o => { o["minimized"] = new JsonArray("backlog", "c3"); Remove(o, "c4"); }); // unfolds and removes Done, folds QA
        var r = BoardJsonMerge.Merge(b, ours, theirs);
        Assert.Equal(["backlog", "c3", "c1"], Json(r)["minimized"]!.AsArray().Select(x => (string?)x));

        var unfoldAll = BoardJsonMerge.Merge(b, With(b, o => o.Remove("minimized")), b);
        Assert.Null(Json(unfoldAll)["minimized"]);
    }

    [Fact]
    public void Column_order_is_this_machines_only_when_it_alone_reordered()
    {
        var ours = With(Base, o => { var c = Cols(o)[3]!; Cols(o).Remove(c); Cols(o).Insert(0, c); });
        var theirs = With(Base, o => Add(o, "c5", "Blocked", at: 2));
        Assert.Equal("c4:Done, c1:To Do, c2:In Progress, c5:Blocked, c3:QA", Names(BoardJsonMerge.Merge(Base, ours, theirs)));

        var both = With(Base, o => { var c = Cols(o)[0]!; Cols(o).Remove(c); Cols(o).Add(c); });
        Assert.Equal("c2:In Progress, c3:QA, c4:Done, c1:To Do", Names(BoardJsonMerge.Merge(Base, ours, both)));
    }

    [Fact]
    public void Other_keys_come_from_the_side_that_changed_them_and_theirs_when_both_did()
    {
        var ours = With(Base, o => { o["prefix"] = "OURS"; o["attentionColumn"] = true; o["nextId"] = 9; });
        var theirs = With(Base, o => { o["prefix"] = "THEIRS"; o["nextId"] = 7; o["version"] = 2; });
        var r = BoardJsonMerge.Merge(Base, ours, theirs);
        var json = Json(r);
        Assert.Equal("THEIRS", (string?)json["prefix"]);
        Assert.True((bool?)json["attentionColumn"]);
        Assert.Equal(2, (int?)json["version"]);
        Assert.Equal(9, (int?)json["nextId"]); // a floor: the higher
        Assert.Contains(r.Notes, n => n.Contains("prefix"));
    }

    [Fact]
    public void Card_order_merges_a_list_at_a_time_and_drops_removed_columns_lists()
    {
        var b = With(Base, o => o["order"] = new JsonObject { ["backlog"] = new JsonArray("T-0001", "T-0002"), ["c3"] = new JsonArray("T-0003") });
        var ours = With(b, o => o["order"]!["backlog"] = new JsonArray("T-0002", "T-0001"));
        var theirs = With(b, o => { o["order"]!["c1"] = new JsonArray("T-0004"); Remove(o, "c3"); });
        var order = Json(BoardJsonMerge.Merge(b, ours, theirs))["order"]!.AsObject();
        Assert.Equal(["T-0002", "T-0001"], order["backlog"]!.AsArray().Select(x => (string?)x));
        Assert.Equal(["T-0004"], order["c1"]!.AsArray().Select(x => (string?)x));
        Assert.Null(order["c3"]);
    }

    [Fact]
    public void No_base_merges_two_boards_added_apart()
    {
        var r = BoardJsonMerge.Merge(null, Base, With(Base, o => Add(o, "c5", "Blocked")));
        Assert.Equal("c1:To Do, c2:In Progress, c3:QA, c4:Done, c5:Blocked", Names(r));
    }

    // the board on disk: the merged board.json written into a folder with cards from both machines

    string Board(string json, params (int N, string Status)[] cards)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N")[..8])).FullName;
        File.WriteAllText(Path.Combine(dir, "board.json"), json);
        Directory.CreateDirectory(Path.Combine(dir, "items"));
        foreach (var (n, status) in cards)
            File.WriteAllText(Path.Combine(dir, "items", $"T-{n:0000} - Card {n}.md"),
                $"# T-{n:0000}: Card {n}\r\n\r\n- **Status:** {status}\r\n- **Priority:**\r\n- **Type:** Task\r\n- **Labels:**\r\n- **Created:** 2026-12-02\r\n- **Done:**\r\n\r\n## Description\r\n\r\nCard {n}.\r\n");
        return dir;
    }

    [Fact]
    public void A_card_made_on_one_machine_in_a_column_the_other_renamed_shows_in_that_column()
    {
        // this machine renamed QA to Review (its own cards were rewritten then); the other made T-0006 in QA
        var ours = With(Base, o => Rename(o, "c3", "Review"));
        var r = BoardJsonMerge.Merge(Base, ours, Base);
        var dir = Board(r.Json, (5, "Review"), (6, "QA"), (7, "In Progress"));
        Assert.Equal(["T-0006"], BoardStore.Load(DiskFileStore.Instance, dir).Lists[Darg.Core.Boards.Board.Unsorted].Select(c => c.Id));

        var fixedCards = BoardStore.FixStatuses(DiskFileStore.Instance, dir, r);
        Assert.Equal([("T-0006", "Review")], fixedCards.Select(c => (c.Id, c.Status)));
        var board = BoardStore.Load(DiskFileStore.Instance, dir);
        Assert.Empty(board.Lists[Darg.Core.Boards.Board.Unsorted]);
        Assert.Equal(["T-0005", "T-0006"], board.Lists["c3"].Select(c => c.Id));
        Assert.Contains("- **Status:** Review\r\n", File.ReadAllText(Path.Combine(dir, "items", "T-0006 - Card 6.md")));
        Assert.Empty(BoardStore.FixStatuses(DiskFileStore.Instance, dir, r)); // nothing left to put right
    }

    [Fact]
    public void Cards_under_both_old_names_go_to_the_name_kept_when_both_renamed()
    {
        var r = BoardJsonMerge.Merge(Base, With(Base, o => Rename(o, "c3", "Review")), With(Base, o => Rename(o, "c3", "Testing")));
        var dir = Board(r.Json, (1, "Review"), (2, "QA"), (3, "testing"));
        BoardStore.FixStatuses(DiskFileStore.Instance, dir, r);
        Assert.Equal(["T-0001", "T-0002", "T-0003"], BoardStore.Load(DiskFileStore.Instance, dir).Lists["c3"].Select(c => c.Id));
    }

    [Fact]
    public void Cards_in_a_column_removed_on_the_other_machine_go_to_the_backlog()
    {
        var r = BoardJsonMerge.Merge(Base, With(Base, o => Rename(o, "c3", "Review")), With(Base, o => Remove(o, "c3")));
        var dir = Board(r.Json, (1, "Review"), (2, "QA"), (3, "Shelved"));
        var fixedCards = BoardStore.FixStatuses(DiskFileStore.Instance, dir, r);
        Assert.Equal(["T-0001", "T-0002"], fixedCards.Select(c => c.Id).Order());
        var board = BoardStore.Load(DiskFileStore.Instance, dir);
        Assert.Equal(["T-0001", "T-0002"], board.Lists[Darg.Core.Boards.Board.Backlog].Select(c => c.Id));
        Assert.Equal(["T-0003"], board.Lists[Darg.Core.Boards.Board.Unsorted].Select(c => c.Id)); // never a column's name: left alone
        Assert.Contains("- **Moved:** ", File.ReadAllText(Path.Combine(dir, "items", "T-0001 - Card 1.md")));
    }

    [Fact]
    public void Cards_moved_to_the_backlog_keep_number_order_when_the_clock_ticks_between_them()
    {
        // WOR-0347: each card was stamped with the time it was written, so two either side of a second came out T-0002, T-0001
        var r = BoardJsonMerge.Merge(Base, With(Base, o => Rename(o, "c3", "Review")), With(Base, o => Remove(o, "c3")));
        var dir = Board(r.Json, (1, "Review"), (2, "QA"));
        var at = new DateTime(2026, 12, 6, 10, 0, 0);
        BoardStore.FixStatuses(DiskFileStore.Instance, dir, r, () => at = at.AddSeconds(1));
        Assert.Equal(["T-0001", "T-0002"], BoardStore.Load(DiskFileStore.Instance, dir).Lists[Darg.Core.Boards.Board.Backlog].Select(c => c.Id));
        Assert.Contains("- **Moved:** 2026-12-06 10:00:01", File.ReadAllText(Path.Combine(dir, "items", "T-0002 - Card 2.md")));
    }

    [Fact]
    public void An_old_name_another_column_now_has_is_left_alone()
    {
        // this machine renamed QA to Review and made a new column named QA
        var r = BoardJsonMerge.Merge(Base, With(Base, o => { Rename(o, "c3", "Review"); Add(o, "c5", "QA"); }), Base);
        Assert.Equal(["QA"], Assert.Single(r.Renamed).OldNames);
        var dir = Board(r.Json, (1, "QA"));
        Assert.Empty(BoardStore.FixStatuses(DiskFileStore.Instance, dir, r));
        Assert.Equal(["T-0001"], BoardStore.Load(DiskFileStore.Instance, dir).Lists["c5"].Select(c => c.Id));
    }
}
