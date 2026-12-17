namespace Darg.Core.Boards;

public static class ArchivedBoards
{
    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor(projectId, instanceFolder))!, "archived-boards");

    public static List<string> Load(string projectId, IFileStore files, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            return files.Exists(file)
                ? files.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception) { return []; }
    }

    public static bool Save(string projectId, IEnumerable<string> boards, IFileStore files, string instanceFolder)
    {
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

    public static int OpenCards(Board board)
    {
        var done = board.Columns.LastOrDefault()?.Id;
        return board.Lists.Where(l => l.Key != Board.Completed && l.Key != done).Sum(l => l.Value.Count);
    }

    public static bool Finished(Board board) => OpenCards(board) == 0;

    public static List<string> Showing(IEnumerable<string> boards, IReadOnlyCollection<string> archived) =>
        boards.Where(b => !archived.Contains(b, StringComparer.OrdinalIgnoreCase)).ToList();
}
