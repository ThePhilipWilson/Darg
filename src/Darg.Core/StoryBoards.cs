using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public static class StoryBoards
{
    public static readonly IReadOnlyList<string> InboxNames = ["Inbox", "Main", "Backlog"];

    public static string? Inbox(IReadOnlyList<string> boards, string? preferred = null) =>
        (preferred is { Length: > 0 } ? boards.FirstOrDefault(b => b.Equals(preferred.Trim(), StringComparison.OrdinalIgnoreCase)) : null)
        ?? InboxNames.Select(n => boards.FirstOrDefault(b => b.Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(b => b is not null)
        ?? boards.FirstOrDefault();

    public const int TitlesPerBoard = 15;

    public static string Prompt(Card card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)> stories)
    {
        var description = card.Description.Trim();
        if (description.Length > 1500) description = description[..1500];
        var lines = new List<string>
        {
            "A project keeps a board per story: one feature or piece of work, planned as a set of cards. New cards land on the " +
            "project's default board and stay there unless they are plainly part of one story.",
            "Move the new card to a story board only when it is clearly one more piece of that story's own work: the same " +
            "feature, something its cards build or need. Reply none when the card is about another part of the app, when it only " +
            "shares a word or a topic with a story (both mention boards, sync, agents or the phone), when it fits only partly, " +
            "when more than one story could take it, or when you aren't sure. Most new cards are none.",
            "First say in two or three short sentences how you decided. Then, on the last line by itself, the answer: one " +
            "board's name exactly as written after \"Board:\" below, or none. Never a card's title.",
            "",
            "Story boards:",
        };
        foreach (var (name, titles) in stories)
        {
            lines.Add($"Board: {name}");
            lines.Add("  Its cards: " + (titles.Count > 0 ? string.Join("; ", titles) : "none yet"));
        }
        lines.AddRange(["", "New card:", "Title: " + card.Title]);
        if (description.Length > 0) lines.Add("Description: " + description);
        return string.Join("\n", lines);
    }

    public static string? Pick(string reply, IReadOnlyList<string> boards)
    {
        var lines = reply.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("```", StringComparison.Ordinal)).ToList();
        if (lines.Count == 0) return null;
        var t = Regex.Replace(lines[^1], @"^(?:[-*]\s+)?(?:\*\*)?(?:(?:final\s+)?answer\s*:\s*)?(?:\*\*)?(?:board\s*:\s*)?", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t.Trim().Trim('"', '\'', '*', '`', '“', '”', '‘', '’', ' '), @"\s+", " ").TrimEnd('.', ' ');
        return boards.FirstOrDefault(b => b.Equals(t, StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<string?> Suggest(Card card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)> stories, TimeSpan? timeout = null, IAgentLauncher? launcher = null)
    {
        var reply = await Haiku.Ask(Prompt(card, stories), timeout ?? TimeSpan.FromSeconds(60), launcher);
        return reply is null ? null : Pick(reply, stories.Select(s => s.Name).ToList());
    }

    public static List<(string Name, IReadOnlyList<string> Titles)> Stories(IFileStore files, string boardsFolder, string inbox, IReadOnlyCollection<string>? leaveOut = null) =>
        BoardStore.List(files, boardsFolder).Where(b => !b.Equals(inbox, StringComparison.OrdinalIgnoreCase))
            .Where(b => leaveOut?.Contains(b, StringComparer.OrdinalIgnoreCase) != true)
            .Select(b => (b, (IReadOnlyList<string>)BoardStore.ReadCards(files, Path.Combine(boardsFolder, b))
                .Where(c => !c.IsStory).OrderByDescending(c => c.Number).Take(TitlesPerBoard).Select(c => c.Title).ToList()))
            .ToList();

    public static async Task<string?> Place(IFileStore files, string boardsFolder, string inbox, string cardId, Func<string, bool>? busy = null,
        Func<Card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)>, Task<string?>>? suggest = null,
        IReadOnlyCollection<string>? leaveOut = null, IAgentLauncher? launcher = null)
    {
        try
        {
            var stories = await Task.Run(() => Stories(files, boardsFolder, inbox, leaveOut));
            if (stories.Count == 0) return null;
            var from = Path.Combine(boardsFolder, inbox);
            if (!Waiting(files, from, cardId, out var card)) return null;
            var to = await (suggest ?? ((c, s) => Suggest(c, s, launcher: launcher)))(card, stories);
            if (to is null) return null;
            if (!Waiting(files, from, cardId, out _) || busy?.Invoke(cardId) == true) return null;
            BoardStore.Transfer(files, from, Path.Combine(boardsFolder, to), cardId);
            return to;
        }
        catch (Exception) { return null; }
    }

    static bool Waiting(IFileStore files, string boardFolder, string cardId, out Card card)
    {
        card = null!;
        var board = BoardStore.Load(files, boardFolder);
        if (board.AllCards.FirstOrDefault(c => c.Id == cardId) is not { } found) return false;
        card = found;
        var place = BoardStore.PlaceOf(found.Status, board.Columns);
        return place == Board.Backlog || place == Board.Unsorted || (board.Columns.Count > 0 && place == board.Columns[0].Id);
    }
}

public static class DefaultBoard
{
    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor(projectId, instanceFolder))!, "default-board");

    public static string? Load(IFileStore files, string projectId, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            return files.Exists(file) && files.ReadAllLines(file).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } name ? name : null;
        }
        catch (Exception) { return null; }
    }

    public static bool Save(IFileStore files, string projectId, string? board, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            if (string.IsNullOrWhiteSpace(board)) { files.Delete(file); return true; }
            files.WriteAllText(file, board.Trim() + Environment.NewLine);
            return true;
        }
        catch (Exception) { return false; }
    }
}

public static class ShownBoards
{
    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ReportStore.FolderFor(projectId, instanceFolder))!, "shown-boards");

    public static List<string> Load(IFileStore files, string projectId, string instanceFolder)
    {
        lock (Gate) if (Waiting.TryGetValue((projectId, instanceFolder), out var waiting)) return [.. waiting.Distinct(StringComparer.OrdinalIgnoreCase)];
        try
        {
            var file = FileFor(projectId, instanceFolder);
            return files.Exists(file)
                ? files.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception) { return []; }
    }

    static readonly object Gate = new();
    static readonly Dictionary<(string, string?), string[]> Waiting = [];
    static Task _writer = Task.CompletedTask;

    public static void SaveLater(IFileStore files, string projectId, IEnumerable<string> boards, string instanceFolder)
    {
        var key = (projectId, instanceFolder);
        var list = boards.ToArray();
        lock (Gate)
        {
            Waiting[key] = list;
            _writer = _writer.ContinueWith(_ =>
            {
                string[] now;
                lock (Gate) { if (!Waiting.TryGetValue(key, out now!)) return; }
                Save(files, projectId, now, instanceFolder);
                lock (Gate) { if (Waiting.TryGetValue(key, out var still) && ReferenceEquals(still, now)) Waiting.Remove(key); }
            }, TaskScheduler.Default);
        }
    }

    public static void Flush() { Task t; lock (Gate) t = _writer; t.Wait(TimeSpan.FromSeconds(10)); }

    public static void Save(IFileStore files, string projectId, IEnumerable<string> boards, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            files.WriteAllLines(file, boards);
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }
}

public static class BoardOrder
{
    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor(projectId, instanceFolder))!, "board-order");

    public static List<string> Load(IFileStore files, string projectId, string instanceFolder)
    {
        lock (Gate) if (Waiting.TryGetValue((projectId, instanceFolder), out var waiting)) return [.. waiting.Distinct(StringComparer.OrdinalIgnoreCase)];
        try
        {
            var file = FileFor(projectId, instanceFolder);
            return files.Exists(file)
                ? files.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception) { return []; }
    }

    static readonly object Gate = new();
    static readonly Dictionary<(string, string?), string[]> Waiting = [];
    static Task _writer = Task.CompletedTask;

    public static void SaveLater(IFileStore files, string projectId, IEnumerable<string> boards, string instanceFolder)
    {
        var key = (projectId, instanceFolder);
        var list = boards.ToArray();
        lock (Gate)
        {
            Waiting[key] = list;
            _writer = _writer.ContinueWith(_ =>
            {
                string[] now;
                lock (Gate) { if (!Waiting.TryGetValue(key, out now!)) return; }
                Save(files, projectId, now, instanceFolder);
                lock (Gate) { if (Waiting.TryGetValue(key, out var still) && ReferenceEquals(still, now)) Waiting.Remove(key); }
            }, TaskScheduler.Default);
        }
    }

    public static void Flush() { Task t; lock (Gate) t = _writer; t.Wait(TimeSpan.FromSeconds(10)); }

    public static void Save(IFileStore files, string projectId, IEnumerable<string> boards, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            files.WriteAllLines(file, boards);
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }

    public static List<string> Arrange(IEnumerable<string> boards, IReadOnlyList<string> saved)
    {
        var all = boards.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
        var first = saved.Where(known.Contains).Select(s => all.First(b => b.Equals(s, StringComparison.OrdinalIgnoreCase))).ToList();
        var placed = new HashSet<string>(first, StringComparer.OrdinalIgnoreCase);
        return [.. first, .. all.Where(b => !placed.Contains(b)).Order(StringComparer.OrdinalIgnoreCase)];
    }

    public static List<string> ByName(IEnumerable<string> boards) => boards.Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static List<string> ByAge(IFileStore files, string boardsFolder, IEnumerable<string> boards) =>
        boards.Select(b => (Name: b, Made: Made(Path.Combine(boardsFolder, b), files)))
            .OrderBy(x => x.Made).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.Name).ToList();

    static DateTime Made(string folder, IFileStore files)
    {
        try { return files.DirectoryExists(folder) ? files.CreatedUtc(folder) : DateTime.MaxValue; }
        catch (Exception) { return DateTime.MaxValue; }
    }
}

public static class BoardRowHeights
{
    public const double Min = 140;
    public const double FitMin = 180;

    public static double[] Fit(double available, IReadOnlyList<double?> set)
    {
        if (set.Count == 0) return [];
        if (set.Count == 1) return [Math.Max(available, Min)];
        var heights = set.Select(h => h is { } v ? Math.Max(Min, Math.Round(v)) : double.NaN).ToArray();
        var unset = heights.Count(double.IsNaN);
        var left = available - heights.Where(h => !double.IsNaN(h)).Sum();
        if (unset > 0)
        {
            var each = Math.Max(FitMin, Math.Floor(left / unset));
            for (var i = 0; i < heights.Length; i++) if (double.IsNaN(heights[i])) heights[i] = each;
        }
        else if (left > 0) heights[^1] += Math.Floor(left);
        return heights;
    }

    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor(projectId, instanceFolder))!, "board-heights");

    public static Dictionary<string, double> Load(IFileStore files, string projectId, string instanceFolder)
    {
        var heights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var file = FileFor(projectId, instanceFolder);
            if (!files.Exists(file)) return heights;
            foreach (var line in files.ReadAllLines(file))
            {
                var tab = line.LastIndexOf('\t');
                if (tab > 0 && double.TryParse(line[(tab + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) && h > 0)
                    heights[line[..tab].Trim()] = h;
            }
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        return heights;
    }

    public static void Save(IFileStore files, string projectId, IReadOnlyDictionary<string, double> heights, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            files.WriteAllLines(file, heights.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => $"{p.Key}\t{Math.Round(p.Value).ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }
}
