namespace Darg.Core.Agents;

public static class CutOffTurn
{
    public static bool StillWorked(string? boardsFolder, string cardId, IFileStore files)
    {
        if (boardsFolder is null || !files.DirectoryExists(boardsFolder)) return false;
        return StillWorkedOn(ProjectBoards.Read(files, boardsFolder).Boards, cardId);
    }

    public static bool StillWorkedOn(IEnumerable<Board> boards, string cardId)
    {
        foreach (var board in boards)
            foreach (var (listId, cards) in board.Lists)
                if (cards.Any(c => c.Id.Equals(cardId, StringComparison.OrdinalIgnoreCase)))
                    return listId == BulkStart.Working(board.Columns)?.Id
                        || BoardColumns.Rework(board.Columns) is { } rework && listId == BoardStore.PlaceOf(rework, board.Columns);
        return false;
    }
}
