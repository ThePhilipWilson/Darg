using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Darg.Core.Boards;

namespace Darg.Core.Agents;

public sealed record WorktreeWork(string Path, string Name, string? Branch, string? Card, string Why, string Summary, bool DamagedIndex, string Fingerprint);

public static partial class WorktreeDecisions
{
    public const string Discard = "Discard";
    public const string Commit = "Commit on its branch";
    public const string Keep = "Keep";

    public const string Label = "worktrees";

    const string Marker = "darg-worktree-kept";

    static readonly TimeSpan CommitWait = TimeSpan.FromMinutes(2);

    public static string PathOf(string tree) => Path.GetFullPath(tree).Replace('\\', '/').TrimEnd('/');

    public static string? Fingerprint(string tree)
    {
        var head = CardTravel.Git(tree, "rev-parse", "HEAD");
        var status = CardTravel.Git(tree, "status", "--porcelain", "--untracked-files=all");
        if (status.Code != 0) return null;
        var diff = CardTravel.Git(tree, TimeSpan.FromSeconds(60), "diff", "HEAD").Output;
        var loose = CardTravel.Git(tree, "ls-files", "--others", "--exclude-standard").Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(f => f.TrimEnd('\r')).Take(200)
            .Select(f => f + " " + CardTravel.Git(tree, "hash-object", "--", f).Output.Trim());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(head.Output.Trim() + "\n" + status.Output + "\n" + diff + "\n" + string.Join("\n", loose))));
    }

    static string? MarkerFile(string tree)
    {
        var admin = CardTravel.Git(tree, "rev-parse", "--absolute-git-dir");
        return admin.Code == 0 && admin.Output.Trim() is { Length: > 0 } dir ? System.IO.Path.Combine(dir, Marker) : null;
    }

    public static bool IsKept(IFileStore files, string tree)
    {
        if (MarkerFile(tree) is not { } marker || !files.Exists(marker)) return false;
        return Fingerprint(tree) is { } now && files.ReadAllText(marker).Trim() == now;
    }

    static void MarkKept(IFileStore files, string tree)
    {
        if (MarkerFile(tree) is { } marker && Fingerprint(tree) is { } now) files.WriteAllText(marker, now);
    }

    public static WorktreeWork? Look(IFileStore files, KeptWorktree k)
    {
        if (k.Path is not { } tree || !k.HoldsWork || !files.DirectoryExists(tree) || Fingerprint(tree) is not { } print) return null;
        if (IsKept(files, tree)) return null;
        var status = CardTravel.Git(tree, "status", "--porcelain", "--untracked-files=all").Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 3).ToList();
        int Count(Func<string, bool> pick) => status.Count(pick);
        var parts = new List<string>();
        void Say(int n, string what) { if (n > 0) parts.Add($"{n} {what}"); }
        Say(Count(l => l[0] == '?'), "untracked");
        Say(Count(l => l[0] is 'D' || l[1] is 'D'), "deleted");
        Say(Count(l => l[0] is 'A'), "added");
        Say(Count(l => l[0] is 'M' or 'R' || l[1] is 'M'), "modified");
        var stat = CardTravel.Git(tree, "diff", "HEAD", "--shortstat").Output.Trim();
        var names = status.Take(15).Select(l => $"`{l[3..].Trim().Trim('"')}`").ToList();
        var summary = (parts.Count > 0 ? string.Join(", ", parts) : "no file changes") + (stat.Length > 0 ? $" ({stat})" : "") +
                      (names.Count > 0 ? ": " + string.Join(", ", names) + (status.Count > names.Count ? $" and {status.Count - names.Count} more" : "") : "");
        var staged = status.Count(l => l[0] == 'D');
        var tracked = CardTravel.Git(tree, "ls-tree", "-r", "--name-only", "HEAD").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        var damaged = staged >= 2 && staged * 2 > tracked;
        return new WorktreeWork(PathOf(tree), k.Name, k.Branch, k.Card, k.Why, summary, damaged, print);
    }

    public static string Title(WorktreeWork w) => $"Worktree {w.Name} holds work: discard, commit or keep it?";

    public static string Description(WorktreeWork w) =>
        "A worktree Darg keeps because it holds work has had no agent and no git activity for a while, so it now needs a decision.\n\n" +
        $"**Worktree:** `{w.Path}`\n" +
        $"**Branch:** {(w.Branch is null ? "none (detached)" : $"`{w.Branch}`")}\n" +
        $"**Card:** {w.Card ?? "none"}\n" +
        $"**Holds:** {w.Why}\n" +
        $"**Changes:** {w.Summary}\n" +
        $"**Index:** {(w.DamagedIndex ? "looks damaged: most of the files are staged as deleted, so the files on disk may be the real work and the index the mess" : "looks fine")}\n";

    public static CardDecision Decision(WorktreeWork w, DateTime now) => new(
        $"What should Darg do with the worktree {w.Name}?",
        [
            new(Discard, "Remove the worktree and whatever it holds that isn't committed; its branch stays. Refused while a program has it open.", DecisionAction.Run, w.DamagedIndex),
            new(Commit, $"Commit everything there as a WIP commit on {w.Branch ?? "its detached head"}; not pushed.", DecisionAction.Run, !w.DamagedIndex),
            new(Keep, "Leave it as it is; Darg asks again only if it changes.", DecisionAction.Run, false),
        ],
        $"{w.Why}.", $"Darg, worktree tending ({now:yyyy-MM-dd HH:mm})");

    public static string? PathIn(string cardText) =>
        PathRx().Match(cardText) is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    static bool Same(string a, string b) =>
        string.Equals(PathOf(a), PathOf(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool OpenFor(IFileStore files, string boardsFolder, string tree)
    {
        foreach (var c in CardIndex.Read(files, boardsFolder))
        {
            if (c.Done || !c.Card.Labels.Contains(Label, StringComparer.OrdinalIgnoreCase)) continue;
            try { if (PathIn(files.ReadAllText(c.File)) is { } p && Same(p, tree)) return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    public static List<Card> Make(IFileStore files, string boardsFolder, string board, IEnumerable<WorktreeWork> works, DateTime now)
    {
        var made = new List<Card>();
        foreach (var w in works)
        {
            if (OpenFor(files, boardsFolder, w.Path)) continue;
            var card = BoardLayouts.Add(files, boardsFolder, board, "attention", Title(w), Description(w), [Label, "decisions"], "", CardTypes.Guess(Title(w), [Label]));
            var file = CardIndex.Find(files, boardsFolder, card.Id)!.File;
            Decision(w, now).WriteTo(files, file);
            made.Add(card);
        }
        return made;
    }

    public static string? Refusal(IFileStore files, string cardText, string answer, Func<string, bool>? busy = null) => Resolve(files, cardText, answer, busy, out _, out _);

    static string? Resolve(IFileStore files, string cardText, string answer, Func<string, bool>? busy, out string repo, out AgentWorktree? worktree)
    {
        repo = ""; worktree = null;
        if (PathIn(cardText) is not { } path) return "This card names no worktree.";
        var tree = System.IO.Path.GetFullPath(path);
        var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(tree)));
        if (root is null || !System.IO.Path.GetFullPath(AgentWorktrees.FolderOf(root)).Equals(System.IO.Path.GetDirectoryName(tree), StringComparison.OrdinalIgnoreCase))
            return $"{path} isn't under a repo's {AgentWorktrees.Folder}.";
        repo = root;
        if (!files.DirectoryExists(tree)) return answer == Discard ? null : $"{path} is gone.";
        worktree = AgentWorktrees.Registered(files, root).FirstOrDefault(w => Same(w.Path, tree));
        if (worktree is null) return $"git doesn't list {path} as a worktree of {root}.";
        if (answer == Keep) return null;
        if (worktree.Card is { } card && busy?.Invoke(card) == true) return $"An agent on {card} is at it again; answer once it is done.";
        if (answer == Discard)
        {
            if (worktree.Locked) return $"{worktree.Name} is locked with git worktree lock.";
            if (AgentWorktrees.Held(files, worktree.Path)) return $"{worktree.Name} is in use: a program has a file open in it or is working there.";
        }
        return null;
    }

    public static (bool Ok, string Text) Answer(IFileStore files, string cardText, string answer, Func<string, bool>? busy = null)
    {
        answer = answer.Trim();
        if (answer is not (Discard or Commit or Keep)) return (false, $"\"{answer}\" isn't Discard, {Commit} or Keep.");
        if (Resolve(files, cardText, answer, busy, out var repo, out var w) is { } refused) return (false, refused);
        if (w is null) return (true, "It was already gone.");
        switch (answer)
        {
            case Keep:
                MarkKept(files, w.Path);
                return (true, $"Kept {w.Name}; Darg asks again only if it changes.");
            case Commit:
            {
                var add = CardTravel.Git(w.Path, CommitWait, "add", "-A");
                if (add.Code != 0) return (false, $"git add failed: {CardTravel.FirstLine(add.Output)}");
                string[] who = CardTravel.Git(w.Path, "config", "user.email").Output.Trim().Length > 0 ? [] : ["-c", "user.name=Darg", "-c", "user.email=darg@localhost"];
                var said = CardTravel.Git(w.Path, CommitWait, [.. who, "commit", "-m", $"WIP: {w.Card ?? w.Name} kept by Darg, committed on a decision"]);
                if (said.Code != 0) return (false, $"git commit failed: {CardTravel.FirstLine(said.Output)}");
                MarkKept(files, w.Path);
                return (true, $"Committed {w.Name}'s work on {w.Branch ?? "its detached head"} as a WIP commit; not pushed.");
            }
            default:
            {
                if (AgentWorktrees.Held(files, w.Path)) return (false, $"{w.Name} is in use: a program has a file open in it.");
                var gone = CardTravel.Git(repo, AgentWorktrees.RemoveWait, "-c", "core.longpaths=true", "worktree", "remove", "--force", w.Path);
                if (!files.DirectoryExists(w.Path)) { AgentWorktrees.ForgetGone(files, repo, w.Path); return (true, $"Removed {w.Name}; its branch {w.Branch ?? "(none)"} stays."); }
                if (!files.Exists(System.IO.Path.Combine(w.Path, ".git")) && files.ForceDeleteTree(w.Path)) return (true, $"Removed {w.Name}.");
                return (false, $"git wouldn't remove {w.Name}: {CardTravel.FirstLine(gone.Output)}");
            }
        }
    }

    [GeneratedRegex(@"\*\*Worktree:\*\*[ \t]*`?([^`\r\n]+)`?")]
    private static partial Regex PathRx();
}
