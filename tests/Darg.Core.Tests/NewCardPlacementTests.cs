namespace Darg.Core.Tests;

public sealed class NewCardPlacementTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("wb-newcard-").FullName;
    readonly string _boards;
    readonly string _main;

    public NewCardPlacementTests()
    {
        _boards = Directory.CreateDirectory(Path.Combine(_root, "tasks")).FullName;
        _main = BoardStore.CreateBoard(DiskFileStore.Instance, _boards, "Main", ["To Do", "QA Ready", "Done"], "T");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    string Text(Card card) => File.ReadAllText(Path.Combine(_main, "items", card.File));

    string DoneId() => BoardStore.Load(DiskFileStore.Instance, _main).Columns.Last().Id;

    [Fact]
    public void A_story_made_in_done_is_a_story_with_a_done_line_today_and_the_rank_it_was_given()
    {
        var rank = CardRank.Spread(3)[1];
        var story = BoardLayouts.Add(DiskFileStore.Instance, _boards, "Main", "done", "Look and feel", "A story.", null, "", "Story", rank);

        Assert.Equal("Story", story.Type);
        Assert.Equal("Done", story.Status);
        Assert.Equal(rank, story.Rank);
        Assert.Contains($"- **Done:** {DateTime.Now:yyyy-MM-dd}", Text(story));
        Assert.Equal(story.Id, BoardStore.Load(DiskFileStore.Instance, _main).Lists[DoneId()].Single().Id);
    }

    [Fact]
    public void A_card_made_with_a_rank_in_done_sorts_by_that_rank_among_the_ranked_cards()
    {
        var keys = CardRank.Spread(3);
        var older = BoardLayouts.Add(DiskFileStore.Instance, _boards, "Main", "done", "Older", "x", null, "", "Task", keys[1]);
        var top = BoardLayouts.Add(DiskFileStore.Instance, _boards, "Main", "done", "Top", "x", null, "", "Story", keys[0]);

        var done = BoardStore.Load(DiskFileStore.Instance, _main).Lists[DoneId()].Select(c => c.Id).ToList();
        Assert.Equal([top.Id, older.Id], done);
    }

    [Fact]
    public void Setting_a_rank_changes_only_that_cards_file()
    {
        var a = BoardLayouts.Add(DiskFileStore.Instance, _boards, "Main", "qa", "A", "x");
        var b = BoardLayouts.Add(DiskFileStore.Instance, _boards, "Main", "qa", "B", "x");
        var bBefore = Text(b);

        BoardStore.SetRank(DiskFileStore.Instance, _main, a.Id, CardRank.Spread(5)[4]);

        Assert.Equal(bBefore, Text(b));
        Assert.Contains($"- **Rank:** {CardRank.Spread(5)[4]}", Text(a));
    }

    [Fact]
    public void A_rank_that_is_not_a_rank_is_refused()
    {
        var a = BoardLayouts.Add(DiskFileStore.Instance, _boards, "Main", "qa", "A", "x");
        Assert.Throws<ArgumentException>(() => BoardStore.SetRank(DiskFileStore.Instance, _main, a.Id, "a0"));
    }
}
