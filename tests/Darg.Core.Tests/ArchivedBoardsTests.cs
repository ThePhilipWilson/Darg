using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0265: a board whose cards are all done can be archived; the names are kept per project beside the shown
/// boards, and archived boards are left out of the tabs and of Haiku's story placing.</summary>
public sealed class ArchivedBoardsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("wb-archived-").FullName;
    string Boards => Path.Combine(_root, "boards");
    string Board(string name) => BoardStore.CreateBoard(DiskFileStore.Instance, Boards, name, ["To Do", "In Progress", "Done"], name[..1].ToUpperInvariant() + "AA");

    [Fact]
    public void The_archived_boards_are_kept_per_project_beside_the_shown_boards()
    {
        Assert.Empty(ArchivedBoards.Load("p", DiskFileStore.Instance, _root));
        Assert.True(ArchivedBoards.Save("p", ["Site", "Art", "site"], DiskFileStore.Instance, _root));
        Assert.Equal(["Art", "Site"], ArchivedBoards.Load("p", DiskFileStore.Instance, _root));
        Assert.Empty(ArchivedBoards.Load("other", DiskFileStore.Instance, _root));
        Assert.Equal(Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor("p", _root))!, "archived-boards"), ArchivedBoards.FileFor("p", _root));
        Assert.True(ArchivedBoards.Save("p", [], DiskFileStore.Instance, _root));
        Assert.False(File.Exists(ArchivedBoards.FileFor("p", _root)));
    }

    [Fact]
    public void A_board_is_finished_once_every_card_is_in_its_done_column_or_Completed()
    {
        var art = Board("Art");
        Assert.True(ArchivedBoards.Finished(BoardStore.Load(DiskFileStore.Instance, art))); // empty: nothing left to do

        var a = BoardStore.Create(DiskFileStore.Instance, art, "paint the sky");
        var b = BoardStore.Create(DiskFileStore.Instance, art, "paint the sea");
        var c = BoardStore.Create(DiskFileStore.Instance, art, "paint the hills");
        BoardStore.Move(DiskFileStore.Instance, art, b.Id, "c2"); // In Progress
        Assert.Equal(3, ArchivedBoards.OpenCards(BoardStore.Load(DiskFileStore.Instance, art)));

        BoardStore.MoveToDone(DiskFileStore.Instance, art, a.Id);
        BoardStore.MoveToDone(DiskFileStore.Instance, art, b.Id);
        Assert.Equal(1, ArchivedBoards.OpenCards(BoardStore.Load(DiskFileStore.Instance, art)));
        Assert.False(ArchivedBoards.Finished(BoardStore.Load(DiskFileStore.Instance, art)));

        BoardStore.Move(DiskFileStore.Instance, art, c.Id, Core.Boards.Board.Completed);
        Assert.Equal(0, ArchivedBoards.OpenCards(BoardStore.Load(DiskFileStore.Instance, art)));
        Assert.True(ArchivedBoards.Finished(BoardStore.Load(DiskFileStore.Instance, art)));
    }

    [Fact]
    public void Archived_boards_are_left_out_of_those_showing_in_their_order() =>
        Assert.Equal(["Site", "Main"], ArchivedBoards.Showing(["Site", "Art", "Main"], ["art", "Gone"]));

    [Fact]
    public async Task Haiku_never_places_a_new_card_on_an_archived_board()
    {
        var main = Board("Main");
        Board("Art");
        Board("Sound");
        var card = BoardStore.Create(DiskFileStore.Instance, main, "a new sound effect");
        IReadOnlyList<(string Name, IReadOnlyList<string> Titles)>? seen = null;
        Assert.Null(await StoryBoards.Place(DiskFileStore.Instance, Boards, "Main", card.Id, suggest: (_, s) => { seen = s; return Task.FromResult<string?>(null); },
            leaveOut: ["sound"]));
        Assert.Equal(["Art"], seen!.Select(s => s.Name));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }
}
