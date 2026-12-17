using Darg.Core;

namespace Darg.Core.Tests;

public sealed class BoardDiskTests : IDisposable
{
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

    [Theory]
    [InlineData("card")]
    [InlineData("board")]
    public void Move_to_done_waits_out_a_reader_holding_a_file_it_writes(string held)
    {
        var path = held == "card" ? Path.Combine(_dir, "items", "T-0003 - Third.md") : Path.Combine(_dir, "board.json");
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAny<IOException>(() => BoardStore.MoveToDone(DiskFileStore.Instance, _dir, "T-0003"));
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

    [Fact]
    public void Move_to_done_gives_up_once_its_wait_is_over()
    {
        using var reader = new FileStream(Path.Combine(_dir, "board.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAny<IOException>(() => BoardStore.MoveToDoneWhenFree(DiskFileStore.Instance, _dir, "T-0003", TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20)));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
