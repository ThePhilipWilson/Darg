using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public sealed class AttentionColumnTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-attn-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void NewBoardsGetTheColumn()
    {
        var f = BoardStore.CreateBoard(DiskFileStore.Instance, _dir, "B");
        Assert.Equal(["To Do", "In Progress", "For Human Attention", "Done"], BoardStore.Load(DiskFileStore.Instance, f).Columns.Select(c => c.Name));
    }

    [Fact]
    public void OldBoardGainsItBeforeTheLastColumnOnce()
    {
        var f = BoardStore.CreateBoard(DiskFileStore.Instance, _dir, "B", ["To Do", "Done"]);
        Assert.True(BoardStore.EnsureAttentionColumn(DiskFileStore.Instance, f));
        Assert.Equal(["To Do", "For Human Attention", "Done"], BoardStore.Load(DiskFileStore.Instance, f).Columns.Select(c => c.Name));
        var id = BoardStore.Load(DiskFileStore.Instance, f).Columns[1].Id;
        BoardStore.RemoveColumn(DiskFileStore.Instance, f, id);
        BoardStore.EnsureAttentionColumn(DiskFileStore.Instance, f);
        Assert.Equal(["To Do", "Done"], BoardStore.Load(DiskFileStore.Instance, f).Columns.Select(c => c.Name));
    }

    [Fact]
    public void A_board_in_a_synced_darg_with_the_column_is_left_unwritten()
    {
        var darg = Path.Combine(_dir, ".darg");
        Directory.CreateDirectory(Path.Combine(darg, ".git"));
        var f = BoardStore.CreateBoard(DiskFileStore.Instance, Path.Combine(darg, "tasks"), "B");
        var before = File.ReadAllText(Path.Combine(f, "board.json"));
        Assert.False(BoardStore.EnsureAttentionColumn(DiskFileStore.Instance, f));
        Assert.Equal(before, File.ReadAllText(Path.Combine(f, "board.json")));
    }

    [Fact]
    public void LegacyNameIsRenamedWithItsCards()
    {
        var f = BoardStore.CreateBoard(DiskFileStore.Instance, _dir, "B", ["To Do", "Needs Phil Attention", "Done"]);
        var card = BoardStore.Create(DiskFileStore.Instance, f, "A card");
        var file = Path.Combine(f, "items", card.File);
        File.WriteAllText(file, File.ReadAllText(file).Replace("Backlog", "Needs Phil Attention"));
        BoardStore.EnsureAttentionColumn(DiskFileStore.Instance, f);
        var b = BoardStore.Load(DiskFileStore.Instance, f);
        Assert.Equal(["To Do", "For Human Attention", "Done"], b.Columns.Select(c => c.Name));
        Assert.Contains("- **Status:** For Human Attention", File.ReadAllText(file));
    }
}
