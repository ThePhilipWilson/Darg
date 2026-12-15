using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

/// <summary>A card this machine made that the other machine also numbered (MER-0006): <see cref="Id"/> is the id both
/// sides use, <see cref="NewId"/> the one this machine's card is to take (past the highest on either side), and
/// <see cref="Files"/> this machine's card file (or files, if it already had two with that id) as absolute paths.</summary>
public sealed record CardClash(string Id, string NewId, string Title, IReadOnlyList<string> Files);

/// <summary>What a sync round does with boards between <c>git fetch</c> and the merge (the merge-safe boards plan, its fourth
/// Question: before the merge, so every mention of an id on this machine still means this machine's card).
/// <see cref="FindClashes"/> only reads; <see cref="BeforeMerge"/> renumbers and commits. Both run git, so call them off
/// the UI thread.</summary>
public static class BoardSync
{
    /// <summary>The boards folder inside a project's <c>.darg</c> worktree.</summary>
    public const string BoardsFolderName = "tasks";

    static readonly Regex CardFileName = new(@"^([A-Z][A-Z0-9]*)-(\d+)(?: - (.*))?\.md$", RegexOptions.IgnoreCase);

    /// <summary>The call a sync round makes between fetch and merge (<see cref="SyncRequest.Clashes"/>), on the <c>.darg</c>
    /// worktree <paramref name="repo"/> and the ref it just fetched (<c>refs/remotes/origin/darg</c>): each clash on its
    /// boards folder (<see cref="FindClashes"/>) is renumbered on this side (<see cref="CardRenumber.Apply"/>, in
    /// <paramref name="project"/>, by default the repo around <c>.darg</c>) and committed on its own with a message naming
    /// both ids (and <paramref name="machine"/>'s trailer); a plan it changed is committed in its repo, not pushed. So the
    /// merge brings the other machine's card in beside this one's. Returns what was renumbered, in id order.</summary>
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
            // the old name of a file git never had (a card not yet committed) is no path to git: only those it has or had
            var tracked = GitRunner.Default.Run(top, "ls-files", "-z").Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var paths = r.Changed.Where(p => File.Exists(Path.Combine(top, p)) || tracked.Contains(p)).ToList();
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

    /// <summary>The cards this machine has that the fetched tree's side doesn't know of, but whose id that side also uses,
    /// each with a new id past the highest with its prefix on either side (MER-0006). A card counts as this machine's
    /// own when its id is on a card file in the working <paramref name="boardsFolder"/> (any board's <c>items/</c> or
    /// <c>.deleted/</c>, committed or not) and on none in the last commit both sides share (<c>git merge-base</c> of
    /// HEAD and <paramref name="fetchedRef"/>), so a card pushed earlier, moved or retitled since on either side, is
    /// never a clash; the other side's are the same in <paramref name="fetchedRef"/>'s tree. With no shared commit
    /// (two machines' first sync of a branch each made apart), a card file with the same name on both sides is taken
    /// as the same card. Clashes come in id order, and two with one prefix get different new ids.
    /// Reads only; <paramref name="repo"/> is the worktree whose top holds the boards folder.</summary>
    public static IReadOnlyList<CardClash> FindClashes(IFileStore files, string repo, string fetchedRef, string boardsFolder)
    {
        var top = Path.GetFullPath(repo).TrimEnd('\\', '/');
        var boards = Path.GetFullPath(boardsFolder).TrimEnd('\\', '/');
        var relative = Path.GetRelativePath(top, boards).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new ArgumentException($"The boards folder {boardsFolder} isn't inside {repo}.", nameof(boardsFolder));
        if (relative == ".") relative = "";

        var theirs = Repo.FilesAt(top, fetchedRef, GitRunner.Default.Git, relative);
        if (theirs is null) return []; // nothing fetched: the remote has no such branch yet
        var theirCards = CardsIn(theirs, relative);
        if (theirCards.Count == 0) return [];

        var mine = LocalCards(boards);
        // WOR-0338: a git call that fails or runs out of time is no answer. Read as "no shared commit" or "a shared commit
        // with no cards", it made every card the remote already had from this machine a clash, renumbered and pushed (seen
        // on a loaded machine). So either answer must be read, or the round stops before the merge and the next one asks again.
        var shared = SharedCommit(top, fetchedRef);
        var known = shared is null ? [] : CardsIn(Repo.FilesAt(top, shared, GitRunner.Default.Git, relative)
                ?? throw new IOException($"git couldn't list the cards in the commit both machines share ({shared[..Math.Min(7, shared.Length)]}), so no card was renumbered."), relative)
            .Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirIds = theirCards.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirNames = theirCards.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var clashing = mine
            .Where(c => !known.Contains(c.Id) && theirIds.Contains(c.Id))
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => shared is not null || !g.Any(c => theirNames.Contains(c.Name))) // no shared commit: the same file is the same card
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

    /// <summary>The last commit HEAD and <paramref name="fetchedRef"/> share, or null when they share none (git's merge-base
    /// answering 1 with nothing said, as for two branches each made apart). Any other failure (a timeout, git not starting,
    /// a bad ref) throws: it says nothing about whether they share a commit.</summary>
    static string? SharedCommit(string top, string fetchedRef)
    {
        var r = GitRunner.Default.Run(top, TimeSpan.FromSeconds(30), "merge-base", "HEAD", fetchedRef);
        if (r.Ok && r.Output.Trim() is { Length: > 0 } sha) return sha;
        if (r.Code == 1 && !r.TimedOut && r.Text.Length == 0) return null;
        throw new IOException($"git couldn't find the commit both machines share ({(r.Text.Length > 0 ? r.Text : $"exit {r.Code}")}), so no card was renumbered.");
    }

    /// <summary>A card file: its id (as the file names it), prefix and number, file name, title and path.</summary>
    sealed record CardFile(string Id, string Prefix, int Number, string Name, string Title, string Path);

    /// <summary>Card files in a tree's listing: <c>&lt;boards&gt;/&lt;board&gt;/items/*.md</c> and <c>.deleted/*.md</c>,
    /// not a sync conflict's .mine copy.</summary>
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

    /// <summary>Card files in the working boards folder, committed or not.</summary>
    static List<CardFile> LocalCards(string boards)
    {
        var cards = new List<CardFile>();
        if (!Directory.Exists(boards)) return cards;
        foreach (var b in Directory.GetDirectories(boards))
            foreach (var sub in new[] { "items", ".deleted" })
            {
                var dir = Path.Combine(b, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.md"))
                    if (!MineCopy.Is(file) && Card(Path.GetFileName(file), file) is { } c) cards.Add(c);
            }
        return cards;
    }

    static CardFile? Card(string name, string path) =>
        CardFileName.Match(name) is { Success: true } m && int.TryParse(m.Groups[2].Value, out var n)
            ? new CardFile($"{m.Groups[1].Value}-{m.Groups[2].Value}", m.Groups[1].Value, n, name, m.Groups[3].Value, path)
            : null;

    /// <summary>The highest number with <paramref name="prefix"/> on the fetched side: on any card file there, and below
    /// the nextId of each of its board.json files with that prefix (a floor, as <see cref="BoardStore.NextId"/> takes it).</summary>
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
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { } // a board.json that won't read gives no floor
        }
        return high;
    }
}
