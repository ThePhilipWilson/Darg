using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>The notes wall on a real folder (WOR-0512): a card file really held open is the point here, and a card file renamed on disk. The rest of the note store is on a memory file store in <c>NotesTests</c>.</summary>
public sealed class NotesDiskTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-notedisk-").FullName;

    [Fact] // WOR-0231: the wall reads its tickets' cards alone, not every card on every board
    public void Ticket_statuses_open_only_the_wanted_cards_files()
    {
        var boards = Directory.CreateDirectory(Path.Combine(_dir, "tasks")).FullName;
        var board = Directory.CreateDirectory(Path.Combine(boards, "Main")).FullName;
        File.WriteAllText(Path.Combine(board, "board.json"), """{"columns":[{"id":"c1","name":"In Progress"}],"prefix":"T","nextId":1,"order":{}}""");
        var wanted = BoardStore.Create(DiskFileStore.Instance, board, "the one a note names");
        var other = BoardStore.Create(DiskFileStore.Instance, board, "nobody's ticket");
        BoardStore.Move(DiskFileStore.Instance, board, wanted.Id, "c1");
        // a card file named for no ID is still found when a wanted ID has no file named for it
        var odd = BoardStore.Create(DiskFileStore.Instance, board, "renamed by hand");
        File.Move(Path.Combine(board, "items", odd.File), Path.Combine(board, "items", "renamed.md"));

        // the other card's file held open with no sharing: reading every card, as before, fails on it
        using (new FileStream(Path.Combine(board, "items", other.File), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
            var statuses = NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance, [wanted.Id, odd.Id, "T-0099", ""]);
            Assert.Equal(2, statuses.Count);
            Assert.Equal("In Progress", statuses[wanted.Id]);
            Assert.Equal("Backlog", statuses[odd.Id]);
        }
        Assert.Empty(NoteStore.TicketStatuses(boards, Darg.Core.Platform.Adapters.DiskFileStore.Instance, []));
        Assert.Empty(NoteStore.TicketStatuses(null, Darg.Core.Platform.Adapters.DiskFileStore.Instance, [wanted.Id]));
    }

    public void Dispose() => Directory.Delete(_dir, true);
}

