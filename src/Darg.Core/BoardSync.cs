using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record CardClash(string Id, string NewId, string Title, IReadOnlyList<string> Files);

public static class BoardSync
{
    public const string BoardsFolderName = "tasks";

    static readonly Regex CardFileName = new(@"^([A-Z][A-Z0-9]*)-(\d+)(?: - (.*))?\.md$", RegexOptions.IgnoreCase);

    public static IReadOnlyList<CardRenumbered> BeforeMerge(IFileStore files, string repo, string fetchedRef, RenumberScope? project = null, MachineMark? machine = null)
    {
        var clashes = FindClashes(files, repo, fetchedRef, Path.Combine(repo, BoardsFolderName));
        if (clashes.Count == 0) return [];
        var top = Path.GetFullPath(repo).TrimEnd('\\', '/');
        project ??= RenumberScope.ForRepo(Path.GetDirectoryName(top)!) with { Darg = top };
        var done = new List<CardRenumbered>();
        foreach (var c in clashes)
        {
            var r = CardRenumber.Apply(files, project, c.Id, c.NewId);
            done.Add(r);
            var tracked = GitRunner.Default.Run(top, "ls-files", "-z").Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var paths = r.Changed.Where(p => files.Exists(Path.Combine(top, p)) || tracked.Contains(p)).ToList();
            if (paths.Count > 0)
            {
                var add = GitRunner.Default.Run(top, ["--literal-pathspecs", "add", "-A", "--", .. paths]);
                if (!add.Ok) throw new IOException($"couldn't stage {r.From}'s renumbering: {add.Text}");
                string[] message = machine is null ? ["-m", r.Message] : ["-m", r.Message, "-m", SyncRound.Trailer(machine)];
                var commit = GitRunner.Default.Run(top, ["--literal-pathspecs", "commit", "-q", .. message, "--", .. paths]);
                if (!commit.Ok) throw new IOException($"couldn't commit {r.From}'s renumbering: {commit.Text}");
                DargSync.Committed(r.Changed.Select(p => Path.Combine(top, p)));
            }
            foreach (var plan in r.Plans) PlanCommits.Commit(plan, $"{r.From} renumbered to {r.To}", null, GitRunner.Default.Git);
        }
        return done;
    }

    public static IReadOnlyList<CardClash> FindClashes(IFileStore files, string repo, string fetchedRef, string boardsFolder)
    {
        var top = Path.GetFullPath(repo).TrimEnd('\\', '/');
        var boards = Path.GetFullPath(boardsFolder).TrimEnd('\\', '/');
        var relative = Path.GetRelativePath(top, boards).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new ArgumentException($"The boards folder {boardsFolder} isn't inside {repo}.", nameof(boardsFolder));
        if (relative == ".") relative = "";

        var theirs = Repo.FilesAt(top, fetchedRef, GitRunner.Default.Git, relative);
        if (theirs is null) return [];
        var theirCards = CardsIn(theirs, relative);
        if (theirCards.Count == 0) return [];

        var mine = LocalCards(files, boards);
        var shared = SharedCommit(top, fetchedRef);
        var known = shared is null ? [] : CardsIn(Repo.FilesAt(top, shared, GitRunner.Default.Git, relative)
                ?? throw new IOException($"git couldn't list the cards in the commit both machines share ({shared[..Math.Min(7, shared.Length)]}), so no card was renumbered."), relative)
            .Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirIds = theirCards.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirNames = theirCards.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var clashing = mine
            .Where(c => !known.Contains(c.Id) && theirIds.Contains(c.Id))
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => shared is not null || !g.Any(c => theirNames.Contains(c.Name)))
            .Select(g => g.OrderBy(c => c.Path, StringComparer.Ordinal).ToList())
            .OrderBy(g => g[0].Prefix, StringComparer.OrdinalIgnoreCase).ThenBy(g => g[0].Number)
            .ToList();
        if (clashing.Count == 0) return [];

        var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var clashes = new List<CardClash>();
        foreach (var g in clashing)
        {
            var prefix = g[0].Prefix;
            if (!next.TryGetValue(prefix, out var n))
                n = Math.Max(BoardStore.NextId(files, boards, prefix), HighestOn(top, fetchedRef, relative, theirs, prefix) + 1);
            next[prefix] = n + 1;
            clashes.Add(new CardClash(g[0].Id, $"{prefix}-{n:0000}", g[0].Title, g.Select(c => c.Path).ToList()));
        }
        return clashes;
    }

    static string? SharedCommit(string top, string fetchedRef)
    {
        var r = GitRunner.Default.Run(top, TimeSpan.FromSeconds(30), "merge-base", "HEAD", fetchedRef);
        if (r.Ok && r.Output.Trim() is { Length: > 0 } sha) return sha;
        if (r.Code == 1 && !r.TimedOut && r.Text.Length == 0) return null;
        throw new IOException($"git couldn't find the commit both machines share ({(r.Text.Length > 0 ? r.Text : $"exit {r.Code}")}), so no card was renumbered.");
    }

    sealed record CardFile(string Id, string Prefix, int Number, string Name, string Title, string Path);

    static List<CardFile> CardsIn(IEnumerable<string> paths, string boardsRelative)
    {
        var cut = boardsRelative.Length == 0 ? 0 : boardsRelative.Length + 1;
        var cards = new List<CardFile>();
        foreach (var p in paths)
        {
            if (p.Length <= cut) continue;
            var parts = p[cut..].Split('/');
            if (parts.Length != 3 || (parts[1] != "items" && parts[1] != ".deleted")) continue;
            if (MineCopy.Is(parts[2]) || Card(parts[2], p) is not { } c) continue;
            cards.Add(c);
        }
        return cards;
    }

    static List<CardFile> LocalCards(IFileStore files, string boards)
    {
        var cards = new List<CardFile>();
        if (!files.DirectoryExists(boards)) return cards;
        foreach (var b in files.Folders(boards))
            foreach (var sub in new[] { "items", ".deleted" })
            {
                var dir = Path.Combine(b, sub);
                if (!files.DirectoryExists(dir)) continue;
                foreach (var file in files.Files(dir, "*.md"))
                    if (!MineCopy.Is(file) && Card(Path.GetFileName(file), file) is { } c) cards.Add(c);
            }
        return cards;
    }

    static CardFile? Card(string name, string path) =>
        CardFileName.Match(name) is { Success: true } m && int.TryParse(m.Groups[2].Value, out var n)
            ? new CardFile($"{m.Groups[1].Value}-{m.Groups[2].Value}", m.Groups[1].Value, n, name, m.Groups[3].Value, path)
            : null;

    static int HighestOn(string top, string rev, string boardsRelative, List<string> paths, string prefix)
    {
        var high = CardsIn(paths, boardsRelative).Where(c => c.Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Number).DefaultIfEmpty(0).Max();
        var cut = boardsRelative.Length == 0 ? 0 : boardsRelative.Length + 1;
        foreach (var p in paths.Where(p => p.Length > cut && p[cut..].Split('/') is [_, "board.json"]))
        {
            try
            {
                if (Repo.FileAt(top, rev, p) is { } text && JsonNode.Parse(text) is JsonObject json
                    && string.Equals((string?)json["prefix"] is { Length: > 0 } bp ? bp : "T", prefix, StringComparison.Ordinal))
                    high = Math.Max(high, ((int?)json["nextId"] ?? 1) - 1);
            }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
        }
        return high;
    }
}
