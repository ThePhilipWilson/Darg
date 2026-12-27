using System.Globalization;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record RenumberScope(string Darg, IReadOnlyList<string> Repos, IReadOnlyList<string> PlanFolders)
{
    public static RenumberScope ForRepo(string repo) =>
        new(Path.Combine(repo, ProjectData.FolderName), [repo], [Path.Combine(repo, "docs", "design")]);
}

public sealed record CardRenumbered(string From, string To, string Title, IReadOnlyList<string> Changed, IReadOnlyList<string> Plans)
{
    public string? BranchRenamed { get; init; }
    public string? BranchKept { get; init; }
    public string File { get; init; } = "";

    public string Text => $"{From} renumbered to {To}: the other machine has a {From}";

    public string Message => $"Darg: {From} renumbered to {To}, clash with the other machine's {From}";
}

public static class CardRenumber
{
    public static event Action<RenumberScope, CardRenumbered>? Renumbered;

    public const string Field = "Renumbered from";

    static readonly ConcurrentDictionary<string, (string From, DateTime When)> Recent = new(StringComparer.OrdinalIgnoreCase);

    public static string? OldIdOf(string id, TimeProvider? clock = null) =>
        Recent.TryGetValue(id, out var r) && (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime - r.When < TimeSpan.FromDays(1) ? r.From : null;

    public static Regex Token(string id) => new($@"(?<![A-Za-z0-9]){Regex.Escape(id)}(?![0-9])");

    public static string Replace(string text, string from, string to) => Token(from).Replace(text, to);

    public static bool ReplaceIn(IFileStore files, string file, string from, string to)
    {
        if (!files.Exists(file)) return false;
        var text = files.ReadAllText(file);
        var now = Replace(text, from, to);
        if (now == text) return false;
        files.WriteAllText(file, now);
        return true;
    }

    public static CardRenumbered Apply(IFileStore files, RenumberScope project, string from, string to, DateTime? today = null, TimeProvider? clock = null)
    {
        from = from.Trim().ToUpperInvariant();
        to = to.Trim().ToUpperInvariant();
        var darg = Path.GetFullPath(project.Darg);
        var boards = Path.Combine(darg, BoardSync.BoardsFolderName);
        var cards = CardFiles(files, boards, from);
        if (cards.Count == 0) throw new ArgumentException($"No card {from} on the boards in {boards}.", nameof(from));
        if (CardFiles(files, boards, to).Count > 0) throw new ArgumentException($"{to} is already a card's id.", nameof(to));
        var card = BoardStore.Parse(files.ReadAllText(cards[0]), cards[0]);
        var title = card?.Title ?? "";
        Recent[to] = (from, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        var changed = new SortedSet<string>(StringComparer.Ordinal);
        string Rel(string path) => Path.GetRelativePath(darg, path).Replace('\\', '/');

        var (renamed, kept) = card is not null && CardBranch.Named(card) is null ? Branch(project.Repos, from, to) : (null, null);

        foreach (var f in TextFiles(files, darg))
            if (ReplaceIn(files, f, from, to)) changed.Add(Rel(f));
        foreach (var f in NoteStore.RenumberTicket(Path.Combine(darg, "notes"), from, to, files)) changed.Add(Rel(f));
        foreach (var (was, now) in ReportStore.RenumberCard(Path.Combine(darg, "reports"), from, to, files)) { changed.Add(Rel(was)); changed.Add(Rel(now)); }
        foreach (var f in AgentStore.RenumberCard(Path.Combine(darg, "agents"), from, to)) changed.Add(Rel(f));

        var date = (today ?? (clock ?? TimeProvider.System).GetLocalNow().DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var cardFile = "";
        foreach (var f in cards)
        {
            var name = Path.GetFileName(f);
            var to2 = Path.Combine(Path.GetDirectoryName(f)!, to + name[from.Length..]);
            var text = files.ReadAllText(f).Replace("\r\n", "\n");
            text = WithProperty(text, $"- **{Field}:** {from} ({date})");
            if (kept is not null) text = WithBranchLine(text, kept);
            files.WriteAllText(f, text);
            DargSync.Deleting(f);
            files.Move(f, to2, overwrite: false);
            changed.Add(Rel(f));
            changed.Add(Rel(to2));
            if (cardFile.Length == 0) cardFile = to2;
        }

        var plans = new List<string>();
        foreach (var folder in project.PlanFolders.Where(files.DirectoryExists))
            foreach (var plan in files.Files(folder, "*.md", recursive: true))
                if (PlanStore.RenumberCard(plan, from, to, title, files)) plans.Add(plan);

        var done = new CardRenumbered(from, to, title, changed.ToList(), plans) { BranchRenamed = renamed, BranchKept = kept, File = cardFile };
        Renumbered?.Invoke(project, done);
        return done;
    }

    public static string NextFree(IFileStore files, string cardFile, string id)
    {
        var prefix = id[..id.LastIndexOf('-')];
        return $"{prefix}-{BoardStore.NextId(files, BoardsOf(cardFile), prefix):0000}";
    }

    static string BoardsOf(string cardFile) => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(cardFile))!)!)!;

    public static CardRenumbered ApplyOne(IFileStore files, string cardFile, string to, DateTime? today = null, TimeProvider? clock = null)
    {
        cardFile = Path.GetFullPath(cardFile);
        to = to.Trim().ToUpperInvariant();
        if (!files.Exists(cardFile) || BoardStore.Parse(files.ReadAllText(cardFile), Path.GetFileName(cardFile)) is not { } card)
            throw new ArgumentException($"{cardFile} isn't a card.", nameof(cardFile));
        var from = card.Id.ToUpperInvariant();
        var boards = BoardsOf(cardFile);
        if (CardFiles(files, boards, to).Count > 0) throw new ArgumentException($"{to} is already a card's id.", nameof(to));
        Recent[to] = (from, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        var date = (today ?? (clock ?? TimeProvider.System).GetLocalNow().DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var text = Replace(files.ReadAllText(cardFile).Replace("\r\n", "\n"), from, to);
        text = WithProperty(text, $"- **{Field}:** {from} ({date})");
        var name = Path.GetFileName(cardFile);
        var newName = Token(from).Match(name) is { Success: true, Index: 0 } ? to + name[from.Length..] : $"{to} - {BoardStore.FileTitle(card.Title)}.md";
        var target = Path.Combine(Path.GetDirectoryName(cardFile)!, newName);
        files.WriteAllText(cardFile, text);
        DargSync.Deleting(cardFile);
        files.Move(cardFile, target, overwrite: false);
        return new CardRenumbered(from, to, card.Title, [cardFile, target], []) { File = target };
    }

    static List<string> CardFiles(IFileStore files, string boards, string id)
    {
        var list = new List<string>();
        if (!files.DirectoryExists(boards)) return list;
        foreach (var b in files.Folders(boards))
            foreach (var sub in new[] { "items", ".deleted" })
            {
                var dir = Path.Combine(b, sub);
                if (!files.DirectoryExists(dir)) continue;
                foreach (var f in files.Files(dir, "*.md"))
                {
                    var name = Path.GetFileName(f);
                    if (MineCopy.Is(name) || !name.StartsWith(id, StringComparison.OrdinalIgnoreCase)) continue;
                    var rest = name[id.Length..];
                    if (rest == ".md" || rest.StartsWith(" - ", StringComparison.Ordinal)) list.Add(f);
                }
            }
        return list.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    static IEnumerable<string> TextFiles(IFileStore files, string darg)
    {
        var boards = Path.Combine(darg, BoardSync.BoardsFolderName);
        if (files.DirectoryExists(boards))
            foreach (var b in files.Folders(boards))
            {
                if (files.Exists(Path.Combine(b, "board.json"))) yield return Path.Combine(b, "board.json");
                foreach (var sub in new[] { "items", ".deleted" })
                    if (files.DirectoryExists(Path.Combine(b, sub)))
                        foreach (var f in files.Files(Path.Combine(b, sub), "*.md"))
                            if (!MineCopy.Is(f)) yield return f;
            }
        var mistakes = Path.Combine(darg, "mistakes");
        if (files.DirectoryExists(mistakes))
            foreach (var f in files.Files(mistakes, "*.md", recursive: true))
                if (!MineCopy.Is(f)) yield return f;
        if (files.Exists(Path.Combine(darg, QueueStore.FileName))) yield return Path.Combine(darg, QueueStore.FileName);
    }

    static string WithProperty(string text, string line)
    {
        var desc = text.IndexOf("\n## ", StringComparison.Ordinal);
        var head = desc < 0 ? text : text[..desc];
        var tail = desc < 0 ? "" : text[desc..];
        var last = Regex.Matches(head, @"^- \*\*[^*\n]+:\*\*[^\n]*$", RegexOptions.Multiline).LastOrDefault();
        if (last is null) return head.TrimEnd('\n') + "\n\n" + line + "\n" + tail;
        return head.Insert(last.Index + last.Length, "\n" + line) + tail;
    }

    static string WithBranchLine(string text, string branch)
    {
        const string heading = "\n## Description\n";
        var d = text.IndexOf(heading, StringComparison.Ordinal);
        if (d < 0)
        {
            var next = text.IndexOf("\n## ", StringComparison.Ordinal);
            var block = $"{heading}\nBranch: {branch}\n";
            return next < 0 ? text.TrimEnd('\n') + "\n" + block : text[..next] + "\n" + block.TrimStart('\n') + text[next..];
        }
        var at = d + heading.Length;
        return text[..at] + $"\nBranch: {branch}\n" + text[at..];
    }

    static (string? Renamed, string? Kept) Branch(IReadOnlyList<string> repos, string from, string to)
    {
        var (old, now) = (from.ToLowerInvariant(), to.ToLowerInvariant());
        string? renamed = null, kept = null;
        foreach (var repo in repos.Where(Repo.IsGit))
        {
            if (!GitRunner.Default.Run(repo, "rev-parse", "-q", "--verify", $"refs/heads/{old}").Ok) continue;
            var pushed = GitRunner.Default.Run(repo, "for-each-ref", "--format=%(refname)", $"refs/remotes/*/{old}").Output.Trim().Length > 0
                         || GitRunner.Default.Run(repo, "config", "--get", $"branch.{old}.remote").Ok;
            if (!pushed && !GitRunner.Default.Run(repo, "rev-parse", "-q", "--verify", $"refs/heads/{now}").Ok
                && GitRunner.Default.Run(repo, "branch", "-m", old, now).Ok)
                renamed = now;
            else kept = old;
        }
        return (kept is null ? renamed : null, kept);
    }
}
