using Darg.Core;

namespace Darg.Core.Tests;

public sealed class ColumnSortTests
{
    readonly MemoryFileStore _files = new();
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-mem-sort", "board");

    public ColumnSortTests()
    {
        _files.WriteAllText(Path.Combine(_dir, "board.json"), """{"columns":[{"id":"c1","name":"To Do"},{"id":"c2","name":"Doing"}],"prefix":"T","nextId":5,"order":{}}""");
    }
    void Make(int n, string title, string created, string? moved = null) =>
        _files.WriteAllText(Path.Combine(_dir, "items", $"T-{n:0000} - {title}.md"),
            $"# T-{n:0000}: {title}\n\n- **Status:** To Do\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** {created}\n" +
            (moved is null ? "" : $"- **Moved:** {moved}\n") + "- **Done:**\n\n## Description\n\nx\n");

    static string[] Ids(IEnumerable<Card> cards) => cards.Select(c => c.Id).ToArray();

    List<Card> Todo() => BoardStore.Load(_files, _dir).Lists["c1"];

    [Fact]
    public void A_move_stamped_a_moment_ago_by_the_given_clock_is_left_alone()
    {
        Make(1, "one", "2026-11-10", "2026-11-12 09:00:00");
        var board = BoardStore.Load(_files, _dir);
        var file = _files.Files(Path.Combine(_dir, "items"))[0];
        string[] Moved(DateTime now)
        {
            var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(now, TimeSpan.Zero));
            clock.SetLocalTimeZone(TimeZoneInfo.Utc);
            var watch = new MovedWatch();
            _files.WriteAllText(file, _files.ReadAllText(file).Replace("**Status:** Doing", "**Status:** To Do"));
            watch.Read(_files, _dir, BoardStore.Load(_files, _dir), clock);
            _files.WriteAllText(file, _files.ReadAllText(file).Replace("**Status:** To Do", "**Status:** Doing"));
            return [.. watch.Read(_files, _dir, BoardStore.Load(_files, _dir), clock)];
        }
        Assert.Empty(Moved(new DateTime(2026, 11, 12, 9, 0, 5)));
        Assert.Equal(["T-0001"], Moved(new DateTime(2026, 11, 12, 12, 0, 0)));
    }
    [Fact]
    public void Each_sort_orders_a_column_and_reverses()
    {
        Make(1, "banana", "2026-11-10", "2026-11-12 09:00:00");
        Make(2, "apple", "2026-11-11", "2026-11-11 08:00:00");
        Make(3, "cherry", "2026-11-12");
        Make(4, "Date", "2026-11-12", "2026-11-12 15:30:00");
        var cards = Todo();

        Assert.Equal("apple banana cherry Date", string.Join(" ", new ColumnSort(SortBy.Title).Apply(cards).Select(c => c.Title)));
        Assert.Equal("Date cherry banana apple", string.Join(" ", new ColumnSort(SortBy.Title, true).Apply(cards).Select(c => c.Title)));
        Assert.Equal(["T-0004", "T-0003", "T-0002", "T-0001"], Ids(new ColumnSort(SortBy.Newest).Apply(cards)));
        Assert.Equal(["T-0001", "T-0002", "T-0003", "T-0004"], Ids(new ColumnSort(SortBy.Newest, true).Apply(cards)));
        Assert.Equal(["T-0002", "T-0003", "T-0001", "T-0004"], Ids(new ColumnSort(SortBy.Longest).Apply(cards)));
        Assert.Equal(["T-0004", "T-0001", "T-0003", "T-0002"], Ids(new ColumnSort(SortBy.Longest, true).Apply(cards)));
        Assert.Equal(Ids(cards), Ids(ColumnSort.Manual.Apply(cards)));
    }

    [Fact]
    public void Moving_a_card_to_another_column_stamps_Moved_and_reordering_does_not()
    {
        Make(1, "one", "2026-11-10", "2020-01-01 00:00:00");
        Make(2, "two", "2026-11-10");
        BoardStore.Move(_files, _dir, "T-0001", "c1", "T-0002");
        Assert.Equal(new DateTime(2020, 1, 1), BoardStore.ReadCards(_files, _dir).Single(c => c.Id == "T-0001").Moved);

        var before = DateTime.Now.AddSeconds(-2);
        BoardStore.Move(_files, _dir, "T-0001", "c2");
        BoardStore.Move(_files, _dir, "T-0002", "c2");
        Assert.All(BoardStore.ReadCards(_files, _dir), c => Assert.True(c.Moved > before, $"{c.Id} Moved {c.Moved}"));
        var text = _files.ReadAllText(_files.Files(Path.Combine(_dir, "items"), "T-0001*")[0]);
        Assert.Equal(1, text.Split("**Moved:**").Length - 1);
    }

    [Fact]
    public void A_card_with_no_Moved_line_gets_one_with_the_other_fields()
    {
        Make(1, "one", "2026-11-10");
        BoardStore.Move(_files, _dir, "T-0001", "c2");
        var text = _files.ReadAllText(_files.Files(Path.Combine(_dir, "items"))[0]);
        Assert.Matches(@"\*\*Created:\*\* 2026-11-10\s+- \*\*Done:\*\*\s+- \*\*Moved:\*\* \d{4}-\d\d-\d\d \d\d:\d\d:\d\d", text);
        Assert.True(text.IndexOf("**Moved:**", StringComparison.Ordinal) < text.IndexOf("## Description", StringComparison.Ordinal));
    }

    [Fact]
    public void A_status_changed_by_hand_is_stamped_on_the_next_read()
    {
        Make(1, "one", "2026-11-10");
        var watch = new MovedWatch();
        Assert.Empty(watch.Read(_files, _dir, BoardStore.Load(_files, _dir)));
        var file = _files.Files(Path.Combine(_dir, "items"))[0];
        _files.WriteAllText(file, _files.ReadAllText(file).Replace("**Status:** To Do", "**Status:** Doing"));
        Assert.Equal(["T-0001"], watch.Read(_files, _dir, BoardStore.Load(_files, _dir)));
        Assert.NotNull(BoardStore.ReadCards(_files, _dir)[0].Moved);
        Assert.Empty(watch.Read(_files, _dir, BoardStore.Load(_files, _dir)));
    }

    [Fact]
    public void Two_files_with_one_id_read_and_are_named_not_stamped()
    {
        Make(1, "one", "2026-11-10");
        Make(2, "two", "2026-11-10");
        var file = _files.Files(Path.Combine(_dir, "items")).Single(f => Path.GetFileName(f).StartsWith("T-0001"));
        var copy = Path.Combine(_dir, "items", "T-0001 - one, old name.md");
        _files.WriteAllText(copy, _files.ReadAllText(file).Replace("**Status:** To Do", "**Status:** Doing"));
        var board = BoardStore.Load(_files, _dir);
        Assert.Equal(2, board.AllCards.Count(c => c.Id == "T-0001"));
        var dup = Assert.Single(board.Duplicates);
        Assert.Equal("T-0001", dup.Id);
        Assert.Equal(2, dup.Files.Count);
        Assert.Contains("T-0001 is in 2 files", board.DuplicatesText);
        var watch = new MovedWatch();
        Assert.Empty(watch.Read(_files, _dir, board));
        _files.WriteAllText(file, _files.ReadAllText(file).Replace("**Status:** To Do", "**Status:** Doing"));
        Assert.Empty(watch.Read(_files, _dir, BoardStore.Load(_files, _dir)));
        var other = _files.Files(Path.Combine(_dir, "items")).Single(f => Path.GetFileName(f).StartsWith("T-0002"));
        _files.WriteAllText(other, _files.ReadAllText(other).Replace("**Status:** To Do", "**Status:** Doing"));
        Assert.Equal(["T-0002"], watch.Read(_files, _dir, BoardStore.Load(_files, _dir)));
    }
}
