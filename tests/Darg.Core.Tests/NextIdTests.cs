using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0001: a new card's number comes from every card file in the project's boards folder (any board's items/
/// and .deleted/, whatever the board's prefix), with board.json's nextId a floor only; a board in a synced .darg never
/// has nextId written.</summary>
public sealed class NextIdTests : IDisposable
{
    readonly string _temp = Directory.CreateTempSubdirectory("darg-nextid-").FullName;
    readonly string _boards;
    readonly string _main;

    public NextIdTests()
    {
        _boards = Directory.CreateDirectory(Path.Combine(_temp, "tasks")).FullName;
        _main = MakeBoard("Main", "WOR", nextId: 4);
        Card(_main, "items", "WOR-0001", "One");
        Card(_main, "items", "WOR-0002", "Two");
        Card(_main, "items", "WOR-0003", "Three");
    }

    string MakeBoard(string name, string prefix, int? nextId, string? boards = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(boards ?? _boards, name, "items")).Parent!.FullName;
        var json = new JsonObject { ["columns"] = new JsonArray(new JsonObject { ["id"] = "c1", ["name"] = "To Do" }), ["prefix"] = prefix, ["order"] = new JsonObject() };
        if (nextId is { } n) json["nextId"] = n;
        File.WriteAllText(Path.Combine(folder, "board.json"), json.ToJsonString());
        return folder;
    }

    static string Card(string board, string sub, string id, string title, string? fileId = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(board, sub)).FullName;
        var file = Path.Combine(dir, $"{fileId ?? id} - {title}.md");
        File.WriteAllText(file, $"# {id}: {title}\n\n- **Status:** Backlog\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** 2026-12-01\n- **Done:**\n\n## Description\n\nAbout {title}.\n");
        return file;
    }

    static int? NextIdIn(string board) => (int?)JsonNode.Parse(File.ReadAllText(Path.Combine(board, "board.json")))!["nextId"];

    [Fact]
    public void A_new_card_numbers_past_a_same_prefix_card_on_a_board_with_another_prefix()
    {
        var art = MakeBoard("Art", "ART", nextId: 2);
        Card(art, "items", "ART-0001", "Sketch");
        Card(art, "items", "WOR-0009", "Moved here from Main");
        Assert.Equal(10, BoardStore.NextId(DiskFileStore.Instance, _boards, "WOR"));
        Assert.Equal("WOR-0010", BoardStore.Create(DiskFileStore.Instance, _main, "New on Main").Id);
        Assert.Equal("ART-0002", BoardStore.Create(DiskFileStore.Instance, art, "New on Art").Id); // WOR cards don't push ART numbers up
    }

    [Fact]
    public void A_new_card_numbers_past_a_deleted_card_on_any_board()
    {
        Card(_main, ".deleted", "WOR-0007", "Deleted on Main");
        Assert.Equal("WOR-0008", BoardStore.Create(DiskFileStore.Instance, _main, "After the deleted one").Id);

        var art = MakeBoard("Art", "ART", nextId: null);
        Card(art, ".deleted", "WOR-0012", "Deleted after a move to Art");
        Assert.Equal("WOR-0013", BoardStore.Create(DiskFileStore.Instance, _main, "After the one deleted on Art").Id);
    }

    [Fact]
    public void A_card_deleted_through_the_store_keeps_its_id_from_being_handed_out_again()
    {
        var made = BoardStore.Create(DiskFileStore.Instance, _main, "Short lived");
        BoardStore.Delete(DiskFileStore.Instance, _main, made.Id);
        File.WriteAllText(Path.Combine(_main, "board.json"), File.ReadAllText(Path.Combine(_main, "board.json")).Replace("\"nextId\": 5", "\"nextId\": 1"));
        Assert.Equal(1, NextIdIn(_main)); // the floor is gone: only the deleted file can stop a reuse
        Assert.NotEqual(made.Id, BoardStore.Create(DiskFileStore.Instance, _main, "Next").Id);
    }

    [Fact]
    public void A_new_card_numbers_past_board_json_nextId_when_that_is_higher()
    {
        File.WriteAllText(Path.Combine(_main, "board.json"), """{"columns":[],"prefix":"WOR","nextId":20,"order":{}}""");
        Assert.Equal("WOR-0020", BoardStore.Create(DiskFileStore.Instance, _main, "Past the floor").Id);
        Assert.Equal(21, NextIdIn(_main)); // not in a synced .darg: still written as a mirror
    }

    [Fact]
    public void Another_same_prefix_boards_nextId_is_a_floor_too()
    {
        MakeBoard("UI", "WOR", nextId: 30);
        Assert.Equal("WOR-0030", BoardStore.Create(DiskFileStore.Instance, _main, "Past UI's floor").Id);
    }

    [Fact]
    public void A_lower_nextId_is_only_a_floor()
    {
        File.WriteAllText(Path.Combine(_main, "board.json"), """{"columns":[],"prefix":"WOR","nextId":1,"order":{}}""");
        Assert.Equal("WOR-0004", BoardStore.Create(DiskFileStore.Instance, _main, "Past the files").Id);
    }

    [Fact]
    public void A_heading_counts_when_the_file_name_says_less()
    {
        Card(_main, "items", "WOR-0040", "Renamed by hand", fileId: "Renamed");
        Assert.Equal(41, BoardStore.NextId(DiskFileStore.Instance, _boards, "WOR"));
    }

    [Fact]
    public void A_sync_conflicts_mine_copy_does_not_count()
    {
        var file = Card(_main, "items", "WOR-0050", "Clash");
        File.Move(file, Path.ChangeExtension(file, null) + ".mine.md");
        Assert.True(MineCopy.Is(Directory.GetFiles(Path.Combine(_main, "items"), "*.mine.md").Single()));
        Assert.Equal(4, BoardStore.NextId(DiskFileStore.Instance, _boards, "WOR"));
    }

    [Fact]
    public void A_new_board_numbers_past_cards_on_every_board()
    {
        var art = MakeBoard("Art", "ART", nextId: null);
        Card(art, ".deleted", "WOR-0015", "Deleted on Art");
        var ui = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "UI", prefix: "WOR");
        Assert.Equal(16, NextIdIn(ui));
        Assert.Equal("WOR-0016", BoardStore.Create(DiskFileStore.Instance, ui, "First on UI").Id);
    }

    [Fact]
    public void Transfer_brings_the_target_boards_nextId_up_to_the_next_id()
    {
        var ui = MakeBoard("UI", "WOR", nextId: 2);
        var art = MakeBoard("Art", "ART", nextId: null);
        Card(art, "items", "WOR-0025", "Stray");
        BoardStore.Transfer(DiskFileStore.Instance, _main, ui, "WOR-0002");
        Assert.Equal(26, NextIdIn(ui));
    }

    [Fact]
    public void A_board_in_a_synced_darg_never_has_nextId_written()
    {
        var darg = Directory.CreateDirectory(Path.Combine(_temp, "repo", ".darg")).FullName;
        File.WriteAllText(Path.Combine(darg, ".git"), "gitdir: ../.git/worktrees/darg\n"); // a worktree of its own
        var boards = Directory.CreateDirectory(Path.Combine(darg, "tasks")).FullName;
        var main = MakeBoard("Main", "WOR", nextId: 4, boards);
        var before = File.ReadAllText(Path.Combine(main, "board.json"));
        Assert.True(BoardStore.InSyncedDarg(Darg.Core.Platform.Adapters.DiskFileStore.Instance, main));

        Card(main, ".deleted", "WOR-0006", "Deleted");
        Assert.Equal("WOR-0007", BoardStore.Create(DiskFileStore.Instance, main, "First").Id);
        Assert.Equal("WOR-0008", BoardStore.Create(DiskFileStore.Instance, main, "Second").Id);
        Assert.Equal(4, NextIdIn(main)); // left as it was: a floor nobody writes

        var ui = BoardStore.CreateBoard(DiskFileStore.Instance, boards, "UI");
        Assert.Null(NextIdIn(ui));
        Assert.Equal("WOR-0009", BoardStore.Create(DiskFileStore.Instance, ui, "On UI").Id);
        BoardStore.Transfer(DiskFileStore.Instance, main, ui, "WOR-0007");
        Assert.Null(NextIdIn(ui));
        Assert.Contains("\"nextId\":4", before);
    }

    [Fact]
    public void A_plain_darg_folder_is_not_synced()
    {
        var boards = Directory.CreateDirectory(Path.Combine(_temp, "repo", ".darg", "tasks")).FullName;
        var main = MakeBoard("Main", "WOR", nextId: 4, boards);
        Assert.False(BoardStore.InSyncedDarg(Darg.Core.Platform.Adapters.DiskFileStore.Instance, main));
        BoardStore.Create(DiskFileStore.Instance, main, "First");
        Assert.Equal(5, NextIdIn(main));
    }

    public void Dispose() { try { Directory.Delete(_temp, true); } catch (IOException) { } }
}
