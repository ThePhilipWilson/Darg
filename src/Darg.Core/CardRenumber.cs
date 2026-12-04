using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Darg.Core;

/// <summary>Where a project's things are, for renumbering a card (MER-0007): its <c>.darg</c> (boards in <c>tasks/</c>,
/// <c>notes/</c>, <c>reports/</c>, <c>mistakes/</c>, <c>agents/</c>, <c>queues.json</c>), its code repos (where the card's
/// branch is) and the folders its plans are in (<c>docs/design</c>).</summary>
public sealed record RenumberScope(string Darg, IReadOnlyList<string> Repos, IReadOnlyList<string> PlanFolders)
{
    /// <summary>A repo's own: its <c>.darg</c>, the repo, and its <c>docs/design</c>.</summary>
    public static RenumberScope ForRepo(string repo) =>
        new(Path.Combine(repo, ProjectData.FolderName), [repo], [Path.Combine(repo, "docs", "design")]);
}

/// <summary>What renumbering a card did: its old and new id, its title, the files in <c>.darg</c> it changed (relative,
/// forward slashes, old names of renamed files too), the plans it changed, and its branch: <see cref="BranchRenamed"/>
/// when it was renamed (never pushed), <see cref="BranchKept"/> when it was pushed and so kept, with a Branch line on the
/// card.</summary>
public sealed record CardRenumbered(string From, string To, string Title, IReadOnlyList<string> Changed, IReadOnlyList<string> Plans)
{
    public string? BranchRenamed { get; init; }
    public string? BranchKept { get; init; }
    /// <summary>The card's file as it is now.</summary>
    public string File { get; init; } = "";

    /// <summary>The status line's words: "WOR-0200 renumbered to WOR-0202: the other machine has a WOR-0200".</summary>
    public string Text => $"{From} renumbered to {To}: the other machine has a {From}";

    /// <summary>The commit's message, ids only (never a title, so nothing from the never-commit list reaches it).</summary>
    public string Message => $"Darg: {From} renumbered to {To}, clash with the other machine's {From}";
}

/// <summary>Changes a card's id on this machine and everything here that points at it (MER-0007; the merge-safe boards plan,
/// "Id clashes"): its heading and file name, with a <c>Renumbered from:</c> line; every mention on every board (Blocked by
/// lines, <c>card:</c> links, bare ids, board.json), in notes (<c>ticket:</c>), reports (their <c>card:</c> property, text and
/// file names), mistake logs and queues; plan rows whose heading is that id with that card's title; saved agents' card ids;
/// and the card's own branch, renamed if it was never pushed, else kept with a Branch line in the card. Run between fetch
/// and merge (<see cref="BoardSync.BeforeMerge"/>), when every mention here still means this machine's card. Commits
/// nothing; blocking (git), so off the UI thread. What lives in the running app (live agents, a decision's phone
/// notification) follows through <see cref="Renumbered"/>.</summary>
public static class CardRenumber
{
    /// <summary>A card was renumbered (raised once its files are done, on the caller's thread): the scope and what was done.</summary>
    public static event Action<RenumberScope, CardRenumbered>? Renumbered;

    /// <summary>The property line naming the id a card had before.</summary>
    public const string Field = "Renumbered from";

    static readonly ConcurrentDictionary<string, (string From, DateTime When)> Recent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The id a card had before a renumber in this process in the last day, or null: a board read that sees the new
    /// id where the old one was takes it for the same card (no decision report or notification for a card "arriving").</summary>
    public static string? OldIdOf(string id) =>
        Recent.TryGetValue(id, out var r) && DateTime.UtcNow - r.When < TimeSpan.FromDays(1) ? r.From : null;

    /// <summary>An id as a whole word: not inside a longer id or number (WOR-0200 isn't in WOR-02001 or XWOR-0200).</summary>
    public static Regex Token(string id) => new($@"(?<![A-Za-z0-9]){Regex.Escape(id)}(?![0-9])");

    /// <summary>Text with every whole-word <paramref name="from"/> made <paramref name="to"/>.</summary>
    public static string Replace(string text, string from, string to) => Token(from).Replace(text, to);

    /// <summary>A file's text with the id replaced, written back only when it changed. Whether it did.</summary>
    public static bool ReplaceIn(string file, string from, string to)
    {
        if (!System.IO.File.Exists(file)) return false;
        var text = System.IO.File.ReadAllText(file);
        var now = Replace(text, from, to);
        if (now == text) return false;
        System.IO.File.WriteAllText(file, now);
        return true;
    }

    /// <summary>Renumber card <paramref name="from"/> to <paramref name="to"/> in <paramref name="project"/>. Throws
    /// <see cref="ArgumentException"/> when there is no such card on its boards or <paramref name="to"/> is taken.</summary>
    public static CardRenumbered Apply(RenumberScope project, string from, string to, DateTime? today = null)
    {
        from = from.Trim().ToUpperInvariant();
        to = to.Trim().ToUpperInvariant();
        var darg = Path.GetFullPath(project.Darg);
        var boards = Path.Combine(darg, BoardSync.BoardsFolderName);
        var files = CardFiles(boards, from);
        if (files.Count == 0) throw new ArgumentException($"No card {from} on the boards in {boards}.", nameof(from));
        if (CardFiles(boards, to).Count > 0) throw new ArgumentException($"{to} is already a card's id.", nameof(to));
        var card = BoardStore.Parse(System.IO.File.ReadAllText(files[0]), files[0]);
        var title = card?.Title ?? "";
        Recent[to] = (from, DateTime.UtcNow); // before anything moves, so a board read meanwhile already knows
        var changed = new SortedSet<string>(StringComparer.Ordinal);
        string Rel(string path) => Path.GetRelativePath(darg, path).Replace('\\', '/');

        // the card's own branch, before its text changes (a card naming another branch carries on there, untouched)
        var (renamed, kept) = card is not null && CardBranch.Named(card) is null ? Branch(project.Repos, from, to) : (null, null);

        // every mention in .darg
        foreach (var f in TextFiles(darg))
            if (ReplaceIn(f, from, to)) changed.Add(Rel(f));
        foreach (var f in NoteStore.RenumberTicket(Path.Combine(darg, "notes"), from, to)) changed.Add(Rel(f));
        foreach (var (was, now) in ReportStore.RenumberCard(Path.Combine(darg, "reports"), from, to)) { changed.Add(Rel(was)); changed.Add(Rel(now)); }
        foreach (var f in AgentStore.RenumberCard(Path.Combine(darg, "agents"), from, to)) changed.Add(Rel(f));

        // the card's file: a new name, and lines saying where it came from (and the branch it keeps)
        var date = (today ?? DateTime.Now).ToString("yyyy-MM-dd");
        var cardFile = "";
        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            var to2 = Path.Combine(Path.GetDirectoryName(f)!, to + name[from.Length..]);
            var text = System.IO.File.ReadAllText(f).Replace("\r\n", "\n");
            text = WithProperty(text, $"- **{Field}:** {from} ({date})");
            if (kept is not null) text = WithBranchLine(text, kept);
            System.IO.File.WriteAllText(f, text);
            DargSync.Deleting(f);
            System.IO.File.Move(f, to2);
            changed.Add(Rel(f));
            changed.Add(Rel(to2));
            if (cardFile.Length == 0) cardFile = to2;
        }

        var plans = new List<string>();
        foreach (var folder in project.PlanFolders.Where(Directory.Exists))
            foreach (var plan in Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories))
                if (PlanStore.RenumberCard(plan, from, to, title)) plans.Add(plan);

        var done = new CardRenumbered(from, to, title, changed.ToList(), plans) { BranchRenamed = renamed, BranchKept = kept, File = cardFile };
        Renumbered?.Invoke(project, done);
        return done;
    }

    /// <summary>The next free id for a card file's prefix: past every card on the boards folder it is in (<see cref="BoardStore.NextId"/>).</summary>
    public static string NextFree(string cardFile, string id)
    {
        var prefix = id[..id.LastIndexOf('-')];
        return $"{prefix}-{BoardStore.NextId(BoardsOf(cardFile), prefix):0000}";
    }

    /// <summary>A card file's boards folder: items (or .deleted), then its board, then the boards folder.</summary>
    static string BoardsOf(string cardFile) => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(cardFile))!)!)!;

    /// <summary>Renumber one card of two that share an id (MER-0008: a duplicate found on a board read): this file's heading,
    /// every mention of the id in its own text and its name, with a <c>Renumbered from:</c> line; and on its own board
    /// (<see cref="BoardStore.FollowRenumber"/>, WOR-0274) board.json's order, and the Blocked by lines when the other card is
    /// on another board. Mentions elsewhere (other boards' Blocked by lines, reports, notes, agents, its branch) are left
    /// alone, since they can't be told apart and the older card keeps the id. <see cref="Renumbered"/> isn't raised (it moves the id's agents and phone
    /// decision, which belong to the older card), but <see cref="OldIdOf"/> knows, so the new id arriving in its column
    /// starts no decision report. Throws <see cref="ArgumentException"/> when the file isn't a card or <paramref name="to"/>
    /// is taken.</summary>
    public static CardRenumbered ApplyOne(string cardFile, string to, DateTime? today = null)
    {
        cardFile = Path.GetFullPath(cardFile);
        to = to.Trim().ToUpperInvariant();
        if (!System.IO.File.Exists(cardFile) || BoardStore.Parse(System.IO.File.ReadAllText(cardFile), Path.GetFileName(cardFile)) is not { } card)
            throw new ArgumentException($"{cardFile} isn't a card.", nameof(cardFile));
        var from = card.Id.ToUpperInvariant();
        var boards = BoardsOf(cardFile);
        if (CardFiles(boards, to).Count > 0) throw new ArgumentException($"{to} is already a card's id.", nameof(to));
        Recent[to] = (from, DateTime.UtcNow);
        var date = (today ?? DateTime.Now).ToString("yyyy-MM-dd");
        var text = Replace(System.IO.File.ReadAllText(cardFile).Replace("\r\n", "\n"), from, to);
        text = WithProperty(text, $"- **{Field}:** {from} ({date})");
        var name = Path.GetFileName(cardFile);
        var newName = Token(from).Match(name) is { Success: true, Index: 0 } ? to + name[from.Length..] : $"{to} - {BoardStore.FileTitle(card.Title)}.md";
        var target = Path.Combine(Path.GetDirectoryName(cardFile)!, newName);
        System.IO.File.WriteAllText(cardFile, text);
        DargSync.Deleting(cardFile);
        System.IO.File.Move(cardFile, target);
        // WOR-0274: its board's order and, when the other card is on another board, this board's Blocked by lines follow it
        var board = Path.GetDirectoryName(Path.GetDirectoryName(target)!)!;
        var followed = BoardStore.FollowRenumber(board, from, to);
        return new CardRenumbered(from, to, card.Title, [cardFile, target, .. followed], []) { File = target };
    }

    /// <summary>Renumber every newer card of each id two or more card files claim (WOR-0274, the board's Fix): each but the
    /// oldest (<see cref="SameId.Cards"/>) gets the next free id through <see cref="ApplyOne"/>, one at a time, so two
    /// newer ones never take the same id. A card that can't be renumbered (gone, held) is named in the errors and the rest
    /// still go. Blocking (files), so off the UI thread when there are many.</summary>
    public static (List<CardRenumbered> Done, List<string> Errors) FixAll(IEnumerable<SameId> duplicates, DateTime? today = null)
    {
        var done = new List<CardRenumbered>();
        var errors = new List<string>();
        foreach (var same in duplicates)
            foreach (var c in same.Cards.Skip(1))
            {
                try { done.Add(ApplyOne(c.File, NextFree(c.File, same.Id), today)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    errors.Add($"{same.Id} \"{c.Card.Title}\" ({c.Board}): {e.Message}");
                }
            }
        return (done, errors);
    }

    /// <summary>The card files with this id on any board's <c>items/</c> or <c>.deleted/</c> (not a .mine copy).</summary>
    static List<string> CardFiles(string boards, string id)
    {
        var list = new List<string>();
        if (!Directory.Exists(boards)) return list;
        foreach (var b in Directory.GetDirectories(boards))
            foreach (var sub in new[] { "items", ".deleted" })
            {
                var dir = Path.Combine(b, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "*.md"))
                {
                    var name = Path.GetFileName(f);
                    if (MineCopy.Is(name) || !name.StartsWith(id, StringComparison.OrdinalIgnoreCase)) continue;
                    var rest = name[id.Length..];
                    if (rest == ".md" || rest.StartsWith(" - ", StringComparison.Ordinal)) list.Add(f);
                }
            }
        return list.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    /// <summary>The files in <c>.darg</c> whose text is rewritten as it is: every board's cards and board.json, mistake logs
    /// and queues. Notes, reports and agents have their own steps.</summary>
    static IEnumerable<string> TextFiles(string darg)
    {
        var boards = Path.Combine(darg, BoardSync.BoardsFolderName);
        if (Directory.Exists(boards))
            foreach (var b in Directory.GetDirectories(boards))
            {
                if (System.IO.File.Exists(Path.Combine(b, "board.json"))) yield return Path.Combine(b, "board.json");
                foreach (var sub in new[] { "items", ".deleted" })
                    if (Directory.Exists(Path.Combine(b, sub)))
                        foreach (var f in Directory.GetFiles(Path.Combine(b, sub), "*.md"))
                            if (!MineCopy.Is(f)) yield return f;
            }
        var mistakes = Path.Combine(darg, "mistakes");
        if (Directory.Exists(mistakes))
            foreach (var f in Directory.GetFiles(mistakes, "*.md", SearchOption.AllDirectories))
                if (!MineCopy.Is(f)) yield return f;
        if (System.IO.File.Exists(Path.Combine(darg, QueueStore.FileName))) yield return Path.Combine(darg, QueueStore.FileName);
    }

    /// <summary>A property line added after the last property (above the first section).</summary>
    static string WithProperty(string text, string line)
    {
        var desc = text.IndexOf("\n## ", StringComparison.Ordinal);
        var head = desc < 0 ? text : text[..desc];
        var tail = desc < 0 ? "" : text[desc..];
        var last = Regex.Matches(head, @"^- \*\*[^*\n]+:\*\*[^\n]*$", RegexOptions.Multiline).LastOrDefault();
        if (last is null) return head.TrimEnd('\n') + "\n\n" + line + "\n" + tail;
        return head.Insert(last.Index + last.Length, "\n" + line) + tail;
    }

    /// <summary>A <c>Branch: name</c> line first in the description (where <see cref="CardBranch.Named"/> reads it), so the
    /// card's agents carry on on the branch it already pushed under its old id.</summary>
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

    /// <summary>The card's own branch (its old id, lower case) in each repo: renamed to the new id when no remote has it,
    /// else kept (its name comes back as the branch the card must name). A repo without it is left alone.</summary>
    static (string? Renamed, string? Kept) Branch(IReadOnlyList<string> repos, string from, string to)
    {
        var (old, now) = (from.ToLowerInvariant(), to.ToLowerInvariant());
        string? renamed = null, kept = null;
        foreach (var repo in repos.Where(Repo.IsGit))
        {
            if (!GitRunner.Run(repo, "rev-parse", "-q", "--verify", $"refs/heads/{old}").Ok) continue;
            var pushed = GitRunner.Run(repo, "for-each-ref", "--format=%(refname)", $"refs/remotes/*/{old}").Output.Trim().Length > 0
                         || GitRunner.Run(repo, "config", "--get", $"branch.{old}.remote").Ok;
            if (!pushed && !GitRunner.Run(repo, "rev-parse", "-q", "--verify", $"refs/heads/{now}").Ok
                && GitRunner.Run(repo, "branch", "-m", old, now).Ok)
                renamed = now;
            else kept = old;
        }
        return (kept is null ? renamed : null, kept);
    }
}
