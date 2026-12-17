namespace Darg.Core.Boards;

public enum CardState { Blocked, Ready, Waiting, Working, RunningQa, NeedsYou, Failed }

public static class CardStates
{
    public static CardState Of(bool agentWorking, bool agentNeedsYou, bool agentFailed, bool qaRunning, bool inAttention, bool blocked,
        bool agentWaiting = false) =>
        agentNeedsYou ? CardState.NeedsYou
        : agentWaiting ? CardState.Waiting
        : qaRunning ? CardState.RunningQa
        : agentWorking ? CardState.Working
        : inAttention ? CardState.NeedsYou
        : agentFailed ? CardState.Failed
        : blocked ? CardState.Blocked
        : CardState.Ready;

    public static string Label(CardState state, string kind = "") => state switch
    {
        CardState.Blocked => "Blocked",
        CardState.Ready => kind == "qa" ? "QA ready" : "Ready to go",
        CardState.Waiting => "Waiting to start",
        CardState.Working => "Agent working",
        CardState.RunningQa => "Running QA",
        CardState.NeedsYou => "Needs you",
        _ => "Agent failed",
    };

    public static bool Splits(string kind) => kind is not ("done" or "completed");

    public static IReadOnlyList<(CardState State, IReadOnlyList<T> Items)> Group<T>(IEnumerable<T> items, Func<T, CardState> stateOf)
    {
        var by = new Dictionary<CardState, List<T>>();
        foreach (var item in items)
        {
            var s = stateOf(item);
            if (!by.TryGetValue(s, out var list)) by[s] = list = [];
            list.Add(item);
        }
        return Enum.GetValues<CardState>().Where(by.ContainsKey).Select(s => (s, (IReadOnlyList<T>)by[s])).ToList();
    }

    public static List<string> MergeColumns(IEnumerable<IReadOnlyList<string>> boards)
    {
        var merged = new List<string>();
        int IndexOf(string name) => merged.FindIndex(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
        foreach (var names in boards)
        {
            var after = -1;
            foreach (var name in names)
            {
                var at = IndexOf(name);
                if (at < 0) { at = after + 1; merged.Insert(at, name); }
                after = at;
            }
        }
        return merged;
    }
}

public static class BoardViews
{
    public const string AllKey = "*";

    public sealed class View(bool all, HashSet<string> split)
    {
        public bool All { get; set; } = all;
        public HashSet<string> Split { get; } = split;
    }

    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ShownBoards.FileFor(projectId, instanceFolder))!, "board-views");

    public static View Load(IFileStore files, string projectId, string instanceFolder)
    {
        var split = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = false;
        try
        {
            var file = FileFor(projectId, instanceFolder);
            if (files.Exists(file))
                foreach (var line in files.ReadAllLines(file))
                {
                    var p = line.Split('\t');
                    if (p[0].Trim() == "all") all = true;
                    else if (p[0].Trim() == "split" && p.Length > 1 && p[1].Trim().Length > 0) split.Add(p[1].Trim());
                }
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        return new View(all, split);
    }

    public static void Save(IFileStore files, string projectId, View view, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            files.WriteAllLines(file, (view.All ? ["all"] : Array.Empty<string>())
                .Concat(view.Split.Order(StringComparer.OrdinalIgnoreCase).Select(b => "split\t" + b)));
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }
}
