using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0008: card ids two card files claim across a project's boards, which of them is the newer, and renumbering
/// that one file alone.</summary>
public sealed class SameIdTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-sameid-").FullName;
    readonly string _boards;

    public SameIdTests() => _boards = Path.Combine(_dir, "tasks");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string CardText(string id, string title, string? created, string body = "") =>
        $"# {id}: {title}\n\n- **Status:** Backlog\n- **Type:** Task\n{(created is null ? "" : $"- **Created:** {created}\n")}- **Done:**\n\n## Description\n\n{body}\n";

    string Put(string board, string id, string title, string? created, string body = "")
    {
        var folder = Path.Combine(_boards, board);
        if (!File.Exists(Path.Combine(folder, "board.json"))) BoardStore.CreateBoard(_boards, board, ["To Do", "Done"], "T");
        var file = Path.Combine(folder, "items", $"{id} - {title}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, CardText(id, title, created, body));
        return file;
    }

    [Fact]
    public void Duplicates_across_boards_are_found_and_ordered_by_created_then_file_time()
    {
        Put("Main", "T-0001", "alone", "2026-11-01");
        var older = Put("Main", "T-0002", "older", "2026-11-01");
        var newer = Put("Story", "T-0002", "newer", "2026-11-20");
        var a = Put("Main", "T-0003", "made first", "2026-11-05");
        var b = Put("Main", "T-0003", "made second", "2026-11-05");
        var noDate = Put("Story", "T-0004", "no created line", null);
        var dated = Put("Main", "T-0004", "dated", "2026-12-01");
        var times = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            [a] = new(2026, 11, 5, 9, 0, 0), [b] = new(2026, 11, 5, 10, 0, 0),
        };

        var found = CardIndex.Duplicates(CardIndex.Read(_boards), f => times.GetValueOrDefault(Path.GetFullPath(f), DateTime.MinValue));

        Assert.Equal(["T-0002", "T-0003", "T-0004"], found.Select(d => d.Id));
        Assert.Equal(newer, found[0].Newest.File);
        Assert.True(found[0].IsNewest(newer));
        Assert.False(found[0].IsNewest(older));
        Assert.Equal("older", found[0].Others(newer).Single().Card.Title);
        Assert.Equal(b, found[1].Newest.File); // same Created: the file made later
        Assert.Equal(noDate, found[2].Newest.File); // no Created line counts as the newer
        Assert.Equal("dated", found[2].Cards[0].Card.Title);
        Assert.Equal("same id as \"older\" on Main", SameId.Chip(found[0].Cards[0], "Story"));
        Assert.Equal("same id as \"older\"", SameId.Chip(found[0].Cards[0], "Main"));
        var text = SameId.Text(found)!;
        Assert.Contains("T-0002 is in 2 card files: \"older\" (Main) and \"newer\" (Story).", text);
        Assert.Contains("Fix gives each newer one the next free id", text);
        Assert.Contains("Fix gives the newer one the next free id", SameId.Text([found[0]]));
        Assert.Null(SameId.Text([]));
    }

    [Fact]
    public void ApplyOne_renumbers_only_that_file_and_leaves_mentions_elsewhere()
    {
        var older = Put("Main", "T-0002", "older", "2026-11-01");
        var newer = Put("Story", "T-0002", "newer", "2026-11-20", "Mentions T-0002 and T-00021.");
        var waiting = Put("Main", "T-0003", "waits", "2026-11-02");
        BoardStore.SetBlockedBy(Path.Combine(_boards, "Main"), "T-0003", ["T-0002"]);

        var to = CardRenumber.NextFree(newer, "T-0002");
        Assert.Equal("T-0004", to);
        var done = CardRenumber.ApplyOne(newer, to, new DateTime(2026, 12, 2));

        Assert.Equal(("T-0002", "T-0004"), (done.From, done.To));
        Assert.False(File.Exists(newer));
        var moved = Path.Combine(_boards, "Story", "items", "T-0004 - newer.md");
        Assert.Equal(moved, done.File);
        var text = File.ReadAllText(moved);
        Assert.StartsWith("# T-0004: newer", text);
        Assert.Contains("- **Renumbered from:** T-0002 (2026-12-02)", text);
        Assert.Contains("Mentions T-0004 and T-00021.", text);
        Assert.Contains("# T-0002: older", File.ReadAllText(older));
        Assert.Contains("T-0002", File.ReadAllText(waiting));
        Assert.Equal("T-0002", CardRenumber.OldIdOf("T-0004"));
        Assert.Empty(CardIndex.Duplicates(CardIndex.Read(_boards)));
        Assert.Throws<ArgumentException>(() => CardRenumber.ApplyOne(older, "T-0004"));
    }

    [Fact]
    public void ApplyOne_names_a_file_whose_name_does_not_start_with_its_id()
    {
        Put("Main", "T-0001", "real", "2026-11-01");
        var odd = Path.Combine(_boards, "Main", "items", "copy of the card.md");
        File.WriteAllText(odd, CardText("T-0001", "copy", "2026-11-03"));
        var done = CardRenumber.ApplyOne(odd, "T-0009");
        Assert.Equal(Path.Combine(_boards, "Main", "items", "T-0009 - copy.md"), done.File);
        Assert.False(File.Exists(odd));
    }

    /// <summary>board.json's backlog order, as the third-party board app keeps it.</summary>
    void Order(string board, params string[] ids)
    {
        var path = Path.Combine(_boards, board, "board.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["order"] = new System.Text.Json.Nodes.JsonObject { ["backlog"] = new System.Text.Json.Nodes.JsonArray(ids.Select(i => (System.Text.Json.Nodes.JsonNode?)i).ToArray()) };
        File.WriteAllText(path, json.ToJsonString());
    }

    List<string> OrderOf(string board) =>
        (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_boards, board, "board.json")))!["order"]!["backlog"] as System.Text.Json.Nodes.JsonArray)!
            .Select(x => (string)x!).ToList();

    [Fact]
    public void FixAll_renumbers_every_newer_card_with_its_boards_order_and_blocked_by_lines()
    {
        // WOR-0274, as on the real boards: an older story board's cards and a plan board's newer cards with the same ids,
        // the plan board's cards waiting on each other
        var older1 = Put("Main", "T-0001", "old one", "2026-11-24");
        var older2 = Put("Main", "T-0002", "old two", "2026-11-24");
        Put("Main", "T-0003", "waits on the old one", "2026-11-24");
        BoardStore.SetBlockedBy(Path.Combine(_boards, "Main"), "T-0003", ["T-0001"]);
        Put("Plan", "T-0001", "plan one", "2026-11-25");
        Put("Plan", "T-0002", "plan two", "2026-11-25");
        Put("Plan", "T-0004", "plan three", "2026-11-25");
        BoardStore.SetBlockedBy(Path.Combine(_boards, "Plan"), "T-0004", ["T-0001", "T-0002"]);
        // and a third copy of T-0002, made later still, on the old board
        Put("Main", "T-0002", "third copy", "2026-11-30");
        Order("Main", "T-0003", "T-0002", "T-0001", "T-0002");
        Order("Plan", "T-0001", "T-0004", "T-0002");

        var dups = CardIndex.Duplicates(CardIndex.Read(_boards));
        Assert.Equal(["T-0001", "T-0002"], dups.Select(d => d.Id));
        var (done, errors) = CardRenumber.FixAll(dups, new DateTime(2026, 12, 3));

        Assert.Empty(errors);
        Assert.Equal([("T-0001", "T-0005", "plan one"), ("T-0002", "T-0006", "plan two"), ("T-0002", "T-0007", "third copy")],
            done.Select(d => (d.From, d.To, d.Title)));
        Assert.Empty(CardIndex.Duplicates(CardIndex.Read(_boards)));
        Assert.Null(SameId.Text(CardIndex.Duplicates(CardIndex.Read(_boards))));
        // the older cards keep their ids and files
        Assert.StartsWith("# T-0001: old one", File.ReadAllText(older1));
        Assert.StartsWith("# T-0002: old two", File.ReadAllText(older2));
        // the plan board's Blocked by and order follow its own cards; the old board's Blocked by stays on its own card
        var plan = BoardStore.Load(Path.Combine(_boards, "Plan"));
        Assert.Equal(["T-0005", "T-0006"], plan.AllCards.Single(c => c.Id == "T-0004").BlockedBy);
        Assert.Equal(["T-0005", "T-0004", "T-0006"], OrderOf("Plan"));
        var main = BoardStore.Load(Path.Combine(_boards, "Main"));
        Assert.Equal(["T-0001"], main.AllCards.Single(c => c.Id == "T-0003").BlockedBy);
        // on the old board both copies were named: the second place is the newer's
        Assert.Equal(["T-0003", "T-0002", "T-0001", "T-0007"], OrderOf("Main"));
        Assert.Contains("- **Renumbered from:** T-0002 (2026-12-03)", File.ReadAllText(Path.Combine(_boards, "Main", "items", "T-0007 - third copy.md")));
    }

    [Fact]
    public void ApplyOne_on_a_same_board_pair_puts_the_new_id_after_the_old_in_the_order_and_leaves_blocked_by()
    {
        Put("Main", "T-0001", "first", "2026-11-01");
        var copy = Put("Main", "T-0001", "copy", "2026-11-02");
        Put("Main", "T-0002", "waits", "2026-11-01");
        BoardStore.SetBlockedBy(Path.Combine(_boards, "Main"), "T-0002", ["T-0001"]);
        Order("Main", "T-0002", "T-0001");

        var done = CardRenumber.ApplyOne(copy, CardRenumber.NextFree(copy, "T-0001"));

        Assert.Equal("T-0003", done.To);
        Assert.Equal(["T-0002", "T-0001", "T-0003"], OrderOf("Main"));
        Assert.Equal(["T-0001"], BoardStore.Load(Path.Combine(_boards, "Main")).AllCards.Single(c => c.Id == "T-0002").BlockedBy);
    }

    [Fact]
    public void FixAll_names_a_card_it_could_not_renumber_and_does_the_rest()
    {
        Put("Main", "T-0001", "first", "2026-11-01");
        var gone = Put("Story", "T-0001", "deleted meanwhile", "2026-11-02");
        Put("Main", "T-0002", "second", "2026-11-01");
        Put("Story", "T-0002", "still here", "2026-11-02");
        var dups = CardIndex.Duplicates(CardIndex.Read(_boards));
        File.Delete(gone);

        var (done, errors) = CardRenumber.FixAll(dups);

        Assert.Equal("T-0002", Assert.Single(done).From);
        Assert.Contains("T-0001 \"deleted meanwhile\" (Story)", Assert.Single(errors));
    }

    [Fact]
    public void Cards_made_at_once_on_two_boards_never_share_an_id()
    {
        // WOR-0274: a plan's Make all and Fettle's new-card at the same moment, on boards with one prefix
        BoardStore.CreateBoard(_boards, "Main", ["To Do", "Done"], "T");
        BoardStore.CreateBoard(_boards, "Story", ["To Do", "Done"], "T");
        var made = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            made.Add(BoardStore.Create(Path.Combine(_boards, i % 2 == 0 ? "Main" : "Story"), $"card {i}").Id));

        Assert.Equal(24, made.Distinct().Count());
        Assert.Empty(CardIndex.Duplicates(CardIndex.Read(_boards)));
    }
}
