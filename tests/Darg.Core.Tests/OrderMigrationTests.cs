using Darg.Core;

namespace Darg.Core.Tests;

public sealed class OrderMigrationTests : IDisposable
{
    const string SyncedBoard = """{"columns":[{"id":"c1","name":"To Do"},{"id":"c2","name":"Done"}],"prefix":"T","order":{"c1":["T-0003","T-0001","T-0002"],"c2":["T-0004"]}}""";

    readonly string _root = Directory.CreateTempSubdirectory("wb-migrate-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    string Repo(string name, bool synced = true)
    {
        var repo = Path.Combine(_root, name);
        var darg = Path.Combine(repo, ".darg");
        Directory.CreateDirectory(Path.Combine(darg, "tasks"));
        if (synced) File.WriteAllText(Path.Combine(darg, ".git"), "gitdir: ../.git/worktrees/darg\n");
        return darg;
    }

    static string Board(string darg, string json = SyncedBoard, string name = "Main")
    {
        var dir = Directory.CreateDirectory(Path.Combine(darg, "tasks", name)).FullName;
        Directory.CreateDirectory(Path.Combine(dir, "items"));
        File.WriteAllText(Path.Combine(dir, "board.json"), json);
        return dir;
    }

    static void Card(string dir, int n, string status, string? rank = null) =>
        File.WriteAllText(Path.Combine(dir, "items", $"T-{n:0000} - Card {n}.md"),
            $"# T-{n:0000}: Card {n}\n\n- **Status:** {status}\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** 2026-11-16\n- **Done:**\n"
            + (rank is null ? "" : $"- **Rank:** {rank}\n")
            + $"\n## Description\n\nAbout card {n}.\n");

    static List<string> Shown(string dir, string list) =>
        BoardStore.Load(DiskFileStore.Instance, dir).Lists[list].Select(c => c.Id).ToList();

    static Dictionary<string, byte[]> Files(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllBytes);

    [Fact]
    public void A_board_with_an_order_is_ranked_from_it_and_shows_the_same_order()
    {
        var darg = Repo("a");
        var dir = Board(darg);
        Card(dir, 1, "To Do");
        Card(dir, 2, "To Do");
        Card(dir, 3, "To Do");
        Card(dir, 4, "Done");

        Assert.Equal(["T-0003", "T-0001", "T-0002"], Shown(dir, "c1"));
        Assert.Equal(["T-0004"], Shown(dir, "c2"));
        Assert.All(BoardStore.Load(DiskFileStore.Instance, dir).Lists["c1"], c => Assert.NotNull(c.Rank));
    }

    [Fact]
    public void A_synced_board_loses_its_order_once_migrated()
    {
        var darg = Repo("b");
        var dir = Board(darg);
        Card(dir, 1, "To Do");
        Card(dir, 2, "To Do");
        Card(dir, 3, "To Do");
        Card(dir, 4, "Done");

        BoardStore.Load(DiskFileStore.Instance, dir);

        Assert.DoesNotContain("\"order\"", File.ReadAllText(Path.Combine(dir, "board.json")));
    }

    [Fact]
    public void Cards_the_order_does_not_name_rank_after_the_named_ones_by_number()
    {
        var darg = Repo("c");
        var dir = Board(darg, """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"T","order":{"c1":["T-0002"]}}""");
        Card(dir, 1, "To Do");
        Card(dir, 2, "To Do");
        Card(dir, 3, "To Do");
        Card(dir, 5, "To Do");

        Assert.Equal(["T-0002", "T-0001", "T-0003", "T-0005"], Shown(dir, "c1"));
    }

    [Fact]
    public void A_card_that_already_has_a_rank_keeps_it_and_unranked_ones_go_after_it()
    {
        var darg = Repo("d");
        var dir = Board(darg, """{"columns":[{"id":"c1","name":"To Do"}],"prefix":"T","order":{"c1":["T-0002","T-0001"]}}""");
        Card(dir, 1, "To Do", "V");
        Card(dir, 2, "To Do");

        var list = BoardStore.Load(DiskFileStore.Instance, dir).Lists["c1"];

        Assert.Equal(["T-0001", "T-0002"], list.Select(c => c.Id));
        Assert.Equal("V", list[0].Rank);
        Assert.True(string.CompareOrdinal(list[0].Rank, list[1].Rank) < 0);
    }

    [Fact]
    public void Two_copies_of_one_board_migrate_to_byte_identical_files()
    {
        var a = Board(Repo("e1"));
        var b = Board(Repo("e2"));
        foreach (var dir in new[] { a, b })
        {
            Card(dir, 1, "To Do");
            Card(dir, 2, "To Do");
            Card(dir, 3, "To Do");
            Card(dir, 4, "Done");
        }

        BoardStore.Load(DiskFileStore.Instance, a);
        BoardStore.Load(DiskFileStore.Instance, b);

        var fa = Files(a);
        var fb = Files(b);
        Assert.Equal(fa.Keys.Order(), fb.Keys.Order());
        foreach (var (name, bytes) in fa) Assert.True(bytes.SequenceEqual(fb[name]), name);
    }

    [Fact]
    public void A_second_load_writes_nothing()
    {
        var darg = Repo("f");
        var dir = Board(darg);
        Card(dir, 1, "To Do");
        Card(dir, 2, "To Do");
        Card(dir, 3, "To Do");
        Card(dir, 4, "Done");
        BoardStore.Load(DiskFileStore.Instance, dir);
        var before = Files(dir);

        BoardStore.Load(DiskFileStore.Instance, dir);

        Assert.Equal(before.Keys.Order(), Files(dir).Keys.Order());
        foreach (var (name, bytes) in before) Assert.True(bytes.SequenceEqual(Files(dir)[name]), name);
    }

    [Fact]
    public void A_board_outside_a_synced_darg_keeps_its_order_as_the_mirror()
    {
        var darg = Repo("g", synced: false);
        var dir = Board(darg);
        Card(dir, 1, "To Do");
        Card(dir, 2, "To Do");
        Card(dir, 3, "To Do");
        Card(dir, 4, "Done");

        Assert.Equal(["T-0003", "T-0001", "T-0002"], Shown(dir, "c1"));
        Assert.Contains("\"order\"", File.ReadAllText(Path.Combine(dir, "board.json")));
        Assert.All(BoardStore.Load(DiskFileStore.Instance, dir).Lists["c1"], c => Assert.NotNull(c.Rank));
    }
}
