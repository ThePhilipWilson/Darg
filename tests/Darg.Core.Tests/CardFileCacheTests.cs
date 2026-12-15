using System.Collections.Concurrent;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0323: a board read opens only the card files that changed since the last read (<see cref="CardFileCache"/>),
/// and the Moved stamp a read writes is known as its own (<see cref="MovedWatch.Wrote"/>), so it sets off no second pass.</summary>
public sealed class CardFileCacheTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Directory.CreateTempSubdirectory("wb-cardcache-").FullName, "board")).FullName;
    readonly ConcurrentQueue<string> _opened = new();
    readonly Action<string, string> _seen;

    public CardFileCacheTests()
    {
        File.WriteAllText(Path.Combine(_dir, "board.json"), """{"columns":[{"id":"c1","name":"To Do"},{"id":"c2","name":"Doing"}],"prefix":"T","nextId":9,"order":{}}""");
        Directory.CreateDirectory(Path.Combine(_dir, "items"));
        var items = Path.GetFullPath(Path.Combine(_dir, "items"));
        _seen = (what, path) => { if (what == "card" && path.StartsWith(items, StringComparison.OrdinalIgnoreCase)) _opened.Enqueue(Path.GetFileName(path)); };
        FileReads.Reading += _seen;
    }

    public void Dispose()
    {
        FileReads.Reading -= _seen;
        try { Directory.Delete(Path.GetDirectoryName(_dir)!, true); } catch (IOException) { }
    }

    string Make(int n, string title, string status = "To Do", DateTime? at = null)
    {
        var file = Path.Combine(_dir, "items", $"T-{n:0000} - {title}.md");
        File.WriteAllText(file, $"# T-{n:0000}: {title}\n\n- **Status:** {status}\n- **Priority:**\n- **Type:** Task\n- **Labels:**\n- **Created:** 2026-12-01\n- **Done:**\n\n## Description\n\nx\n");
        File.SetLastWriteTimeUtc(file, at ?? DateTime.UtcNow.AddMinutes(-5)); // written a while ago: past the racy window
        return file;
    }

    List<string> Opened() { var l = new List<string>(); while (_opened.TryDequeue(out var f)) l.Add(f); return l; }

    [Fact]
    public void A_read_after_one_card_changed_opens_that_card_alone()
    {
        for (var i = 1; i <= 6; i++) Make(i, $"card {i}");
        Assert.Equal(6, BoardStore.Load(DiskFileStore.Instance, _dir).AllCards.Count());
        Assert.Equal(6, Opened().Count); // the first read opens each

        Assert.Equal(6, BoardStore.Load(DiskFileStore.Instance, _dir).AllCards.Count());
        Assert.Empty(Opened()); // nothing changed: nothing opened

        // an agent moves card 3 (its Status line: a new size and write time)
        Make(3, "card 3", "Doing", DateTime.UtcNow.AddMinutes(-1));
        var board = BoardStore.Load(DiskFileStore.Instance, _dir);
        Assert.Equal(["T-0003 - card 3.md"], Opened());
        Assert.Equal("T-0003", Assert.Single(board.Lists["c2"]).Id);
        Assert.Equal(5, board.Lists["c1"].Count);
    }

    [Fact]
    public void A_change_keeping_size_and_write_time_is_seen_while_the_file_is_fresh()
    {
        // two writes in one timestamp tick, the same length: the read that came between can't be trusted (as git's racy check)
        var at = DateTime.UtcNow;
        var file = Make(1, "alpha", "To Do", at);
        Assert.Equal("alpha", Assert.Single(BoardStore.ReadCards(DiskFileStore.Instance, _dir)).Title);
        File.WriteAllText(file, File.ReadAllText(file).Replace("alpha", "gamma"));
        File.SetLastWriteTimeUtc(file, at);
        Assert.Equal("gamma", Assert.Single(BoardStore.ReadCards(DiskFileStore.Instance, _dir)).Title);
    }

    [Fact]
    public void Cards_made_and_deleted_since_come_and_go()
    {
        Make(1, "one");
        var two = Make(2, "two");
        Assert.Equal(2, BoardStore.ReadCards(DiskFileStore.Instance, _dir).Count);
        File.Delete(two);
        Make(3, "three");
        Assert.Equal(["T-0001", "T-0003"], BoardStore.ReadCards(DiskFileStore.Instance, _dir).Select(c => c.Id).Order().ToArray());
        Opened();
        // a file that isn't a card is remembered as none, so it isn't opened each read either
        File.WriteAllText(Path.Combine(_dir, "items", "notes.md"), "no heading here");
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "items", "notes.md"), DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal(2, BoardStore.ReadCards(DiskFileStore.Instance, _dir).Count);
        Assert.Equal(["notes.md"], Opened());
        Assert.Equal(2, BoardStore.ReadCards(DiskFileStore.Instance, _dir).Count);
        Assert.Empty(Opened());
    }

    [Fact]
    public void A_derived_read_opens_the_file_again_only_once_it_changed()
    {
        var file = Make(1, "one");
        var calls = 0;
        string? Title(string text) { calls++; return BoardStore.Parse(text, "x")?.Title; }
        Assert.Equal("one", CardFileCache.Of(Darg.Core.Platform.Adapters.DiskFileStore.Instance, file, Title));
        Assert.Equal("one", CardFileCache.Of(Darg.Core.Platform.Adapters.DiskFileStore.Instance, file, Title));
        Assert.Equal(1, calls);
        File.WriteAllText(file, File.ReadAllText(file).Replace("# T-0001: one", "# T-0001: one, renamed"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal("one, renamed", CardFileCache.Of(Darg.Core.Platform.Adapters.DiskFileStore.Instance, file, Title));
        Assert.Equal(2, calls);
        File.Delete(file);
        Assert.Null(CardFileCache.Of(Darg.Core.Platform.Adapters.DiskFileStore.Instance, file, Title));
    }

    [Fact]
    public void The_moved_stamp_a_read_writes_is_its_own_until_someone_else_writes()
    {
        var file = Make(1, "one");
        var watch = new MovedWatch();
        Assert.Empty(watch.Read(DiskFileStore.Instance, _dir, BoardStore.Load(DiskFileStore.Instance, _dir)));
        Assert.False(watch.Wrote(file));
        Make(1, "one", "Doing", DateTime.UtcNow.AddMinutes(-1)); // an agent moves it
        Assert.Equal(["T-0001"], watch.Read(DiskFileStore.Instance, _dir, BoardStore.Load(DiskFileStore.Instance, _dir)));
        Assert.True(watch.Wrote(file)); // the stamp: the watcher's event for it needs no pass
        Assert.NotNull(Assert.Single(BoardStore.ReadCards(DiskFileStore.Instance, _dir)).Moved);
        File.AppendAllText(file, "more\n"); // someone else writes after
        Assert.False(watch.Wrote(file));
        Assert.False(watch.Wrote(Path.Combine(_dir, "items", "T-0002 - other.md")));
    }
}
