using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0512: the Moved stamp against a card file really held open by a reader, which only a disk can play, and the sorts file (not on the file store). The rest is in <see cref="ColumnSortTests"/> on memory.</summary>
public sealed class ColumnSortDiskTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Directory.CreateTempSubdirectory("wb-sort-").FullName, "board")).FullName;

    public ColumnSortDiskTests()
    {
        File.WriteAllText(Path.Combine(_dir, "board.json"), """{"columns":[{"id":"c1","name":"To Do"},{"id":"c2","name":"Doing"}],"prefix":"T","nextId":5,"order":{}}""");
        Directory.CreateDirectory(Path.Combine(_dir, "items"));
    }

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch (IOException) { } }

    void Make(int n, string title, string created, string? moved = null) =>
        File.WriteAllText(Path.Combine(_dir, "items", $"T-{n:0000} - {title}.md"),
            $"# T-{n:0000}: {title}\n\n- **Status:** To Do\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** {created}\n" +
            (moved is null ? "" : $"- **Moved:** {moved}\n") + "- **Done:**\n\n## Description\n\nx\n");

    static string[] Ids(IEnumerable<Card> cards) => cards.Select(c => c.Id).ToArray();

    List<Card> Todo() => BoardStore.Load(DiskFileStore.Instance, _dir).Lists["c1"];

    [Fact]
    public void A_stamp_whose_file_is_held_is_written_by_a_later_read()
    {
        // WOR-0346: another read of the board had the card file open as the stamp was written; the write failed, the new
        // place was learned all the same, and the card was never stamped
        Make(1, "one", "2026-11-10");
        var watch = new MovedWatch();
        watch.Read(DiskFileStore.Instance, _dir, BoardStore.Load(DiskFileStore.Instance, _dir));
        var file = Directory.GetFiles(Path.Combine(_dir, "items"))[0];
        File.WriteAllText(file, File.ReadAllText(file).Replace("**Status:** To Do", "**Status:** Doing"));
        var board = BoardStore.Load(DiskFileStore.Instance, _dir);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) // as File.ReadAllText holds it
        {
            Assert.Empty(watch.Read(DiskFileStore.Instance, _dir, board));
            Assert.True(watch.Missed);
        }
        Assert.Null(BoardStore.ReadCards(DiskFileStore.Instance, _dir)[0].Moved);
        Assert.Equal(["T-0001"], watch.Read(DiskFileStore.Instance, _dir, BoardStore.Load(DiskFileStore.Instance, _dir)));
        Assert.False(watch.Missed);
        Assert.NotNull(BoardStore.ReadCards(DiskFileStore.Instance, _dir)[0].Moved);
    }

    [Fact]
    public void A_file_held_for_good_is_given_up_after_a_few_reads()
    {
        Make(1, "one", "2026-11-10");
        var watch = new MovedWatch();
        watch.Read(DiskFileStore.Instance, _dir, BoardStore.Load(DiskFileStore.Instance, _dir));
        var file = Directory.GetFiles(Path.Combine(_dir, "items"))[0];
        File.WriteAllText(file, File.ReadAllText(file).Replace("**Status:** To Do", "**Status:** Doing"));
        var board = BoardStore.Load(DiskFileStore.Instance, _dir);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (var i = 1; i < MovedWatch.MaxMisses; i++) { watch.Read(DiskFileStore.Instance, _dir, board); Assert.True(watch.Missed); }
            watch.Read(DiskFileStore.Instance, _dir, board);
            Assert.False(watch.Missed); // no pass asked for every 300 ms for ever
        }
        Assert.Empty(watch.Read(DiskFileStore.Instance, _dir, BoardStore.Load(DiskFileStore.Instance, _dir))); // its place was taken unstamped
    }

    [Fact]
    public void Sorts_are_kept_per_column_and_manual_is_not_kept()
    {
        var instance = Directory.CreateTempSubdirectory("wb-sorts-").FullName;
        try
        {
            ColumnSorts.Save("p", new Dictionary<string, ColumnSort> { ["Main/c1"] = new(SortBy.Longest, true), ["Main/c2"] = ColumnSort.Manual }, instance);
            var loaded = ColumnSorts.Load("p", instance);
            Assert.Equal(new ColumnSort(SortBy.Longest, true), loaded["Main/c1"]);
            Assert.False(loaded.ContainsKey("Main/c2"));
        }
        finally { Directory.Delete(instance, true); }
    }
}
