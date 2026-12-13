namespace Darg.Core.Boards;

/// <summary>Boards put away once their work is done (WOR-0265): out of the Board section's tabs, the All board, Move to
/// board and Haiku's story placing, listed under Archived instead, from where Restore brings one back. A board's folder
/// stays where it is, so its cards are still found by id (blockers, card links, the API) and a third-party board app
/// still sees it; only the list of names is kept, in a file per project beside <see cref="ShownBoards"/>
/// (archived-boards, a board name a line), so it goes where the project's .darg goes.</summary>
public static class ArchivedBoards
{
    public static string FileFor(string projectId, string? instanceFolder = null) =>
        Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor(projectId, instanceFolder))!, "archived-boards");

    /// <summary>The archived boards' names, as kept (a name with no board left is kept too: restored, it's simply gone).</summary>
    public static List<string> Load(string projectId, string? instanceFolder = null, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
        try
        {
            var file = FileFor(projectId, instanceFolder);
            return files.Exists(file)
                ? files.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception) { return []; }
    }

    /// <summary>Keep the archived boards, A to Z; none deletes the file. False when it couldn't be written.</summary>
    public static bool Save(string projectId, IEnumerable<string> boards, string? instanceFolder = null, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
        try
        {
            var file = FileFor(projectId, instanceFolder);
            var names = boards.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0) { if (files.Exists(file)) files.Delete(file); return true; }
            files.WriteAllLines(file, names);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>The cards on the board not yet done: everything but its done (last) column and Completed. A board
    /// can be archived at 0 (an empty board too).</summary>
    public static int OpenCards(Board board)
    {
        var done = board.Columns.LastOrDefault()?.Id;
        return board.Lists.Where(l => l.Key != Board.Completed && l.Key != done).Sum(l => l.Value.Count);
    }

    /// <summary>Every card on the board is done or Completed, so it can be archived.</summary>
    public static bool Finished(Board board) => OpenCards(board) == 0;

    /// <summary>The boards that show (in the tabs, the All board, Move to board): those not archived, in the given order.</summary>
    public static List<string> Showing(IEnumerable<string> boards, IReadOnlyCollection<string> archived) =>
        boards.Where(b => !archived.Contains(b, StringComparer.OrdinalIgnoreCase)).ToList();
}
