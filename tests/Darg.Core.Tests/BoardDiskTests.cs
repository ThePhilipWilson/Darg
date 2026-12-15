using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>The board store on a real folder (WOR-0512): the one place a file really held open by another reader is the point,
/// and the end-to-end check that the store's files are the ones a disk keeps. The rest of the store is in <see cref="BoardTests"/>
/// on a memory file store.</summary>
public sealed class BoardDiskTests : IDisposable
{
    // The board gets a folder of its own: %TEMP% holds other tests' boards, and Create numbers past them all.
    readonly string _root = Directory.CreateTempSubdirectory("wb-board-").FullName;
    readonly string _dir;

    public BoardDiskTests()
    {
        _dir = Directory.CreateDirectory(Path.Combine(_root, "board")).FullName;
        File.WriteAllText(Path.Combine(_dir, "board.json"), "{\"columns\":[{\"id\":\"c1\",\"name\":\"To Do\"},{\"id\":\"c2\",\"name\":\"In Progress\"},{\"id\":\"c3\",\"name\":\"Done\"}],\"prefix\":\"T\",\"nextId\":5,\"order\":{\"c1\":[\"T-0003\"]}}");
        Directory.CreateDirectory(Path.Combine(_dir, "items"));
        File.WriteAllText(Path.Combine(_dir, "items", "T-0003 - Third.md"),
            "# T-0003: Third\r\n\r\n- **Status:** To Do\r\n- **Priority:**\r\n- **Type:** Task\r\n- **Labels:** engine\r\n- **Created:** 2026-11-16\r\n- **Done:**\r\n\r\n## Description\r\n\r\nAbout Third.\r\n");
    }

    [Fact]
    public void A_card_is_read_moved_and_deleted_on_a_real_folder()
    {
        Assert.Equal(["T-0003"], BoardStore.Load(DiskFileStore.Instance, _dir).Lists["c1"].Select(c => c.Id));
        BoardStore.Move(DiskFileStore.Instance, _dir, "T-0003", "c2");
        Assert.Contains("- **Status:** In Progress\r\n", File.ReadAllText(Path.Combine(_dir, "items", "T-0003 - Third.md")));
        BoardStore.Delete(DiskFileStore.Instance, _dir, "T-0003");
        Assert.True(File.Exists(Path.Combine(_dir, ".deleted", "T-0003 - Third.md")));
    }

    /// <summary>WOR-0253 (third QA pass, finding 5): a flow passing sets off a read of every board, and the move to done met
    /// it. With the card file or board.json held a moment by a reader, the move waits it out and lands whole: Status, Done
    /// date and board.json's order all say done. WOR-0378: the reader lets go on a thread of its own, not the pool: in a full
    /// suite beside another the pool was starved, its Task.Delay never came back inside the move's 10 s, and the test failed
    /// though the move was right.</summary>
    [Theory]
    [InlineData("card")]
    [InlineData("board")]
    public void Move_to_done_waits_out_a_reader_holding_a_file_it_writes(string held)
    {
        var path = held == "card" ? Path.Combine(_dir, "items", "T-0003 - Third.md") : Path.Combine(_dir, "board.json");
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); // as File.ReadAllText opens it
        Assert.ThrowsAny<IOException>(() => BoardStore.MoveToDone(DiskFileStore.Instance, _dir, "T-0003")); // the move alone fails, as it did
        var release = new Thread(() => { Thread.Sleep(400); reader.Dispose(); }) { IsBackground = true };
        release.Start();
        Assert.Equal("c3", BoardStore.MoveToDoneWhenFree(DiskFileStore.Instance, _dir, "T-0003", TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(20)));
        release.Join();
        Assert.Equal(["T-0003"], BoardStore.Load(DiskFileStore.Instance, _dir).Lists["c3"].Select(c => c.Id));
        Assert.Empty(BoardStore.Load(DiskFileStore.Instance, _dir).Lists["c1"]);
        var text = File.ReadAllText(Path.Combine(_dir, "items", "T-0003 - Third.md"));
        Assert.Contains("- **Status:** Done\r\n", text);
        Assert.Contains($"- **Done:** {DateTime.Now:yyyy-MM-dd}\r\n", text);
    }

    /// <summary>A file held past the wait is still an error the caller hears of.</summary>
    [Fact]
    public void Move_to_done_gives_up_once_its_wait_is_over()
    {
        using var reader = new FileStream(Path.Combine(_dir, "board.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAny<IOException>(() => BoardStore.MoveToDoneWhenFree(DiskFileStore.Instance, _dir, "T-0003", TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20)));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
