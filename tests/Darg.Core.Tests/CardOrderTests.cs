using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0003: a card's place in its list is a Rank line in its own file, so a move writes only that card.</summary>
public sealed class CardOrderTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("wb-rank-").FullName;
    readonly string _boards;
    readonly string _dir;

    public CardOrderTests()
    {
        _boards = Directory.CreateDirectory(Path.Combine(_root, "repo", ".darg", "tasks")).FullName;
        _dir = NewBoard("Main", """{"columns":[{"id":"c1","name":"To Do"},{"id":"c2","name":"Done"}],"prefix":"T","order":{}}""");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>Make the .darg a worktree of its own, as a synced one is.</summary>
    void Synced() => File.WriteAllText(Path.Combine(_root, "repo", ".darg", ".git"), "gitdir: ../.git/worktrees/darg\n");

    string NewBoard(string name, string json)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_boards, name)).FullName;
        Directory.CreateDirectory(Path.Combine(dir, "items"));
        File.WriteAllText(Path.Combine(dir, "board.json"), json);
        return dir;
    }

    void Card(int n, string status, string? rank = null, string? moved = null, string? dir = null) =>
        File.WriteAllText(Path.Combine(dir ?? _dir, "items", $"T-{n:0000} - Card {n}.md"),
            $"# T-{n:0000}: Card {n}\n\n- **Status:** {status}\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** 2026-11-16\n- **Done:**\n"
            + (moved is null ? "" : $"- **Moved:** {moved}\n") + (rank is null ? "" : $"- **Rank:** {rank}\n")
            + $"\n## Description\n\nAbout card {n}.\n");

    IEnumerable<string> Ids(string list, string? dir = null) => BoardStore.Load(DiskFileStore.Instance, dir ?? _dir).Lists[list].Select(c => c.Id);

    Dictionary<string, byte[]> Files() =>
        Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);

    static List<string> Changed(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after) =>
        after.Keys.Union(before.Keys).Where(f => !before.TryGetValue(f, out var b) || !after.TryGetValue(f, out var a) || !a.SequenceEqual(b))
            .Select(Path.GetFileName).OfType<string>().ToList();

    [Fact]
    public void Ordering_a_list_by_number_saves_it_and_leaves_other_lists_alone()
    {
        Card(3, "To Do", "V");
        Card(1, "To Do", "k");
        Card(2, "To Do", "s");
        Card(11, "To Do");
        Card(5, "Done", "a");
        Card(4, "Done", "z"); // Done is 5 then 4, and stays so
        var other = File.ReadAllText(Path.Combine(_dir, "items", "T-0005 - Card 5.md"));

        BoardStore.OrderByNumber(DiskFileStore.Instance, _dir, "c1");

        Assert.Equal(["T-0001", "T-0002", "T-0003", "T-0011"], Ids("c1"));
        Assert.Equal(["T-0005", "T-0004"], Ids("c2"));
        Assert.Equal(other, File.ReadAllText(Path.Combine(_dir, "items", "T-0005 - Card 5.md")));
        Assert.Equal(["T-0001", "T-0002", "T-0003", "T-0011"], Ids("c1")); // survives a fresh read
    }

    [Fact]
    public void Dragging_a_card_between_two_others_writes_only_that_card()
    {
        Synced();
        Card(1, "To Do", "V");
        Card(2, "To Do", "k");
        Card(3, "To Do", "s");
        Card(4, "Done", "V");
        var before = Files();

        BoardStore.Move(DiskFileStore.Instance, _dir, "T-0004", "c1", "T-0002"); // between T-0001 and T-0002

        Assert.Equal(["T-0004 - Card 4.md"], Changed(before, Files())); // board.json's bytes are the same
        Assert.Equal(["T-0001", "T-0004", "T-0002", "T-0003"], Ids("c1"));
        var moved = BoardStore.Load(DiskFileStore.Instance, _dir).Lists["c1"][1];
        Assert.Equal("To Do", moved.Status);
        Assert.True(string.CompareOrdinal("V", moved.Rank) < 0 && string.CompareOrdinal(moved.Rank, "k") < 0, moved.Rank);

        before = Files();
        BoardStore.Move(DiskFileStore.Instance, _dir, "T-0003", "c1", "T-0001"); // within the list, to the top
        Assert.Equal(["T-0003 - Card 3.md"], Changed(before, Files()));
        Assert.Equal(["T-0003", "T-0001", "T-0004", "T-0002"], Ids("c1"));
    }

    [Fact]
    public void A_list_shows_unranked_arrivals_newest_first_then_ranks_then_the_old_order()
    {
        File.WriteAllText(Path.Combine(_dir, "board.json"),
            """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"T","order":{"c1":["T-0007","T-0006"]}}""");
        Card(1, "To Do", "b");
        Card(2, "To Do", "a");
        Card(3, "To Do", "b");                                   // ties with T-0001: by number
        Card(4, "To Do", moved: "2026-11-20 10:00:00");          // no rank, in no order: at the top, newest first
        Card(5, "To Do", moved: "2026-11-21 09:00:00");
        Card(6, "To Do");                                        // no rank, but the old order names them: after the ranked
        Card(7, "To Do");
        Card(8, "To Do", "not a key!");                          // a rank that isn't a key is none

        var b = BoardStore.Load(DiskFileStore.Instance, _dir);
        Assert.Equal(["T-0005", "T-0004", "T-0008", "T-0002", "T-0001", "T-0003", "T-0007", "T-0006"], b.Lists["c1"].Select(c => c.Id));
        Assert.Null(b.Lists["c1"].Single(c => c.Id == "T-0008").Rank);
    }

    [Fact]
    public void A_list_with_no_ranks_is_ranked_as_it_shows_the_first_time_a_card_lands_in_it()
    {
        File.WriteAllText(Path.Combine(_dir, "board.json"),
            """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"T","order":{"c1":["T-0003","T-0001","T-0002"]}}""");
        Card(1, "To Do");
        Card(2, "To Do");
        Card(3, "To Do");
        Card(4, "Backlog");

        BoardStore.Move(DiskFileStore.Instance, _dir, "T-0004", "c1", "T-0002");

        var list = BoardStore.Load(DiskFileStore.Instance, _dir).Lists["c1"];
        Assert.Equal(["T-0003", "T-0001", "T-0004", "T-0002"], list.Select(c => c.Id));
        Assert.All(list, c => Assert.NotNull(c.Rank));
        Assert.Equal(list.Select(c => c.Rank).Order(StringComparer.Ordinal), list.Select(c => c.Rank)); // strictly in order
        Assert.Equal(4, list.Select(c => c.Rank).Distinct().Count());
    }

    [Fact]
    public void Outside_a_synced_darg_board_json_order_mirrors_the_list()
    {
        Card(1, "To Do", "V");
        Card(2, "To Do", "k");
        Card(3, "Backlog");

        BoardStore.Move(DiskFileStore.Instance, _dir, "T-0003", "c1", "T-0002");

        var json = File.ReadAllText(Path.Combine(_dir, "board.json"));
        Assert.Matches("\"c1\": \\[\\s*\"T-0001\",\\s*\"T-0003\",\\s*\"T-0002\"\\s*\\]", json);
    }

    [Fact]
    public void Two_cards_that_tie_can_have_one_dropped_between_them()
    {
        Synced();
        Card(1, "To Do", "V");
        Card(2, "To Do", "V"); // both machines put a card in one place
        Card(3, "Backlog");

        BoardStore.Move(DiskFileStore.Instance, _dir, "T-0003", "c1", "T-0002");

        Assert.Equal(["T-0001", "T-0003", "T-0002"], Ids("c1"));
    }

    [Fact]
    public void Several_cards_dropped_before_one_keep_the_order_they_were_dropped_in()
    {
        Synced();
        Card(1, "To Do", "V");
        Card(2, "Backlog", "V");
        Card(3, "Backlog", "k");
        foreach (var id in new[] { "T-0003", "T-0002" }) BoardStore.Move(DiskFileStore.Instance, _dir, id, "c1", "T-0001");
        Assert.Equal(["T-0003", "T-0002", "T-0001"], Ids("c1"));
    }

    [Fact]
    public void A_new_card_is_ranked_after_the_backlogs_last_and_a_synced_board_json_is_untouched()
    {
        Synced();
        Card(1, "Backlog", "V");
        Card(2, "Backlog", "k");
        var json = File.ReadAllBytes(Path.Combine(_dir, "board.json"));

        var made = BoardStore.Create(DiskFileStore.Instance, _dir, "New one");

        Assert.Equal(["T-0001", "T-0002", made.Id], Ids(Board.Backlog));
        Assert.True(string.CompareOrdinal("k", made.Rank) < 0, made.Rank);
        Assert.Equal(json, File.ReadAllBytes(Path.Combine(_dir, "board.json")));
    }

    [Fact]
    public void A_card_brought_from_another_board_lands_at_the_end_of_its_list()
    {
        Synced();
        var other = NewBoard("Other", """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"T"}""");
        Card(1, "To Do", "V");
        Card(2, "To Do", "k");
        Card(3, "To Do", "0A", dir: other); // a rank that would put it first here

        BoardStore.Transfer(DiskFileStore.Instance, other, _dir, "T-0003");

        Assert.Equal(["T-0001", "T-0002", "T-0003"], Ids("c1"));
    }

    [Fact]
    public void A_removed_columns_cards_go_to_the_end_of_the_backlog_in_their_order()
    {
        Synced();
        Card(1, "Backlog", "V");
        Card(2, "To Do", "k");
        Card(3, "To Do", "a");

        BoardStore.RemoveColumn(DiskFileStore.Instance, _dir, "c1");

        Assert.Equal(["T-0001", "T-0003", "T-0002"], Ids(Board.Backlog));
    }

    [Fact]
    public void The_phones_move_before_a_card_lands_where_the_boards_does()
    {
        Synced();
        Card(1, "To Do", "V");
        Card(2, "To Do", "k");
        Card(3, "Backlog");

        BoardLayouts.Move(DiskFileStore.Instance, _boards, "T-0003", "To Do", "T-0002");

        Assert.Equal(["T-0001", "T-0003", "T-0002"], Ids("c1"));
    }
}
