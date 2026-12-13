using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

/// <summary>A worktree git knows under a repo's <see cref="AgentWorktrees.Folder"/>: its folder, the branch it has checked
/// out (null when detached) and whether it is locked (<c>git worktree lock</c>).</summary>
public sealed record AgentWorktree(string Path, string Name, string? Branch, bool Locked)
{
    /// <summary>The card its name is for (<see cref="AgentWorktrees.CardOf"/>), or null.</summary>
    public string? Card => AgentWorktrees.CardOf(Name);
}

/// <summary>A worktree Darg left in place, and why: work that would be lost, or something still using it.</summary>
public sealed record KeptWorktree(string Name, string? Card, string Why)
{
    /// <summary>The kept worktree holds work only it has (changes not committed, commits on no other branch or remote).</summary>
    public bool HoldsWork { get; init; }

    /// <summary>Kept because a program has a file open in it or is working there: worth trying again once it ends.</summary>
    public bool InUse { get; init; }

    /// <summary>As Setup lists it: the folder's name and why it stays.</summary>
    public string Text => $"{Name}: {Why}";
}

/// <summary>What one clean-up did: worktrees removed, those kept with why, and leftover folders (a removal that stopped
/// partway) deleted or still held.</summary>
public sealed record WorktreeSweep(IReadOnlyList<string> Removed, IReadOnlyList<KeptWorktree> Kept, IReadOnlyList<string> LeftoversDeleted,
    IReadOnlyList<string> LeftoversHeld)
{
    public static readonly WorktreeSweep Nothing = new([], [], [], []);
}

/// <summary>How much <see cref="AgentWorktrees.Folder"/> takes: bytes and the folders in it.</summary>
public sealed record WorktreeSize(long Bytes, int Folders);

/// <summary>Agents' worktrees in <c>.claude/worktrees</c> (WOR-0275). Card agents make one per card
/// (<see cref="CardBranch.Worktree"/>) and QA agents their own, each a whole checkout with its build output (about 1.5 GB
/// for this repo), and they piled up: 149 of them, 107 GB. Most (120) weren't worktrees any more: on Windows
/// <c>git worktree remove</c> stops at the first file it can't delete (a build server, a test host or a debug copy of the
/// app holding a file, or a session still in the folder) but drops the worktree from git all the same, so the half-deleted
/// folder is something git no longer knows and no one cleans up. The rest were worktrees agents never removed.
/// <para>So: a card's worktrees go once its agents are done with it (<see cref="ForCard"/>), anything left is swept
/// (<see cref="Sweep"/>), and a removal first checks nothing holds the folder (<see cref="Held"/>), so it doesn't leave a
/// leftover itself; leftovers are deleted as far as they can be, past held files, and tried again later. A worktree whose
/// changes aren't committed, or whose commits are on no other branch or remote, is kept and named (<see cref="KeptWorktree"/>).
/// The branch is never deleted, so its commits stay whatever happens to the folder. Every call runs git or walks the
/// disk: off the UI thread.</para></summary>
public static partial class AgentWorktrees
{
    /// <summary>Where agents' worktrees go, relative to the repo.</summary>
    public const string Folder = ".claude/worktrees";

    /// <summary>The warning's size when the instance names none (<see cref="InstanceConfig.WorktreeWarnGb"/>).</summary>
    public const int DefaultWarnGb = 20;

    /// <summary>A worktree git has seen nothing done in for this long is free to sweep (an agent working in it runs git).</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);

    /// <summary>A leftover folder is deleted once nothing in it has changed for this long (one just made by
    /// <c>git worktree add</c> has no <c>.git</c> file for a moment).</summary>
    public static readonly TimeSpan LeftoverAge = TimeSpan.FromMinutes(10);

    /// <summary>The live copy's worktree (<see cref="LiveCopy"/>): never touched.</summary>
    const string LiveName = "live";

    /// <summary>How long <c>git worktree remove</c> may take: a whole checkout with its build output.</summary>
    internal static readonly TimeSpan RemoveWait = TimeSpan.FromMinutes(3);

    [GeneratedRegex(@"(?<![A-Za-z])(?<p>[A-Za-z]{1,5})-?(?<n>\d{4})(?!\d)")]
    private static partial Regex CardInName();

    /// <summary>The card a worktree's folder name is for, as agents name them: <c>wor-0275</c>, <c>qa-wor0253-mut</c>,
    /// <c>dar-0006-s</c>, <c>qa-age-0003b</c> are WOR-0275, WOR-0253, DAR-0006, AGE-0003. Null when it names none.</summary>
    public static string? CardOf(string name)
    {
        var m = CardInName().Matches(name).FirstOrDefault(m => !m.Groups["p"].Value.Equals("qa", StringComparison.OrdinalIgnoreCase))
                ?? CardInName().Match(name);
        return m.Success ? $"{m.Groups["p"].Value.ToUpperInvariant()}-{m.Groups["n"].Value}" : null;
    }

    /// <summary>The folder for <paramref name="repo"/>.</summary>
    public static string FolderOf(string repo) => Path.Combine(repo, ".claude", "worktrees");

    /// <summary>The worktrees git knows under <paramref name="repo"/>'s <see cref="Folder"/>.</summary>
    /// <param name="includeMissing">Also those whose folder is gone (git's to prune).</param>
    public static List<AgentWorktree> Registered(string repo, bool includeMissing = false)
    {
        var list = new List<AgentWorktree>();
        if (!Repo.IsGit(repo)) return list;
        var root = Norm(FolderOf(repo)) + Path.DirectorySeparatorChar;
        string? path = null, branch = null;
        var locked = false;
        void Flush()
        {
            // a worktree whose folder is gone already is git's to prune, not ours
            if (path is not null && Norm(path).StartsWith(root, Cmp) && Norm(path).Length > root.Length && (includeMissing || Directory.Exists(path)))
                list.Add(new(Norm(path), Path.GetFileName(Norm(path)), branch, locked));
            (path, branch, locked) = (null, null, false);
        }
        foreach (var raw in CardTravel.Git(repo, "worktree", "list", "--porcelain").Output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) { Flush(); path = line[9..]; }
            else if (line.StartsWith("branch refs/heads/", StringComparison.Ordinal)) branch = line[18..];
            else if (line == "locked" || line.StartsWith("locked ", StringComparison.Ordinal)) locked = true;
        }
        Flush();
        return list;
    }

    /// <summary>Folders under the worktrees folder that git doesn't know and that have no <c>.git</c>: what's left of a
    /// removal that stopped partway. Ones changed in the last <paramref name="age"/> are left out, and so is a folder that
    /// holds worktrees further down (QA agents' <c>qa/&lt;agent&gt;/&lt;tree&gt;</c>, WOR-0277).</summary>
    public static List<string> Leftovers(string repo, TimeSpan? age = null)
    {
        var folder = FolderOf(repo);
        if (!Directory.Exists(folder)) return [];
        var known = Registered(repo, includeMissing: true).Select(w => w.Path).ToList();
        var before = DateTime.UtcNow - (age ?? LeftoverAge);
        var list = new List<string>();
        foreach (var dir in SafeDirs(folder))
        {
            var path = Norm(dir);
            var inside = path + Path.DirectorySeparatorChar;
            if (known.Any(k => k.Equals(path, Cmp) || k.StartsWith(inside, Cmp)) || Path.GetFileName(path).Equals(LiveName, Cmp)) continue;
            if (File.Exists(Path.Combine(path, ".git")) || Directory.Exists(Path.Combine(path, ".git"))) continue;
            if (LastChange(path) > before) continue;
            list.Add(path);
        }
        return list;
    }

    /// <summary>What a worktree holds that removing it would lose, or null when nothing: changes not committed (untracked
    /// files too; ignored ones such as build output don't count) or commits on no other branch and no remote.</summary>
    public static string? WorkIn(string tree, string? branch)
    {
        var status = CardTravel.Git(tree, "status", "--porcelain");
        if (status.Code != 0) return $"git couldn't read it: {CardTravel.FirstLine(status.Output)}";
        var changed = status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => l.Trim().Length > 0);
        if (changed > 0) return changed == 1 ? "1 change not committed" : $"{changed} changes not committed";
        string[] others = branch is null ? ["--branches", "--remotes"] : [$"--exclude={branch}", "--branches", "--remotes"];
        var ahead = CardTravel.Git(tree, ["rev-list", "--count", "HEAD", "--not", .. others]);
        if (ahead.Code != 0 || !int.TryParse(ahead.Output.Trim(), out var n)) return $"git couldn't read its commits: {CardTravel.FirstLine(ahead.Output)}";
        return n == 0 ? null : n == 1 ? "1 commit on no other branch or remote" : $"{n} commits on no other branch or remote";
    }

    /// <summary>Something has a file open in the folder, or is in it (a session, a shell, a build server): Windows then
    /// refuses to rename it, and would refuse to delete those files, leaving a half-removed folder. Tried by renaming the
    /// folder and back. Elsewhere nothing holds a folder and this is false.</summary>
    public static bool Held(string tree)
    {
        if (!Directory.Exists(tree)) return false;
        var probe = tree.TrimEnd('/', '\\') + ".darg-check";
        try { Directory.Move(tree, probe); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        for (var i = 0; ; i++)
        {
            try { Directory.Move(probe, tree); return false; }
            // WOR-0419: a scanner opening the folder the moment it was renamed can hold it for seconds on a loaded machine;
            // giving up left the worktree under the probe's name, so it gets as long as a git call does before throwing
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && i < 150) { Thread.Sleep(200); }
        }
    }

    /// <summary>Remove one worktree if nothing would be lost and nothing holds it: null when removed, else why it stays.</summary>
    /// <param name="busy">Whether an agent here is on a card, asked fresh just before anything is removed (WOR-0439): the
    /// caller's earlier answer may be minutes old by the time its turn comes, and an agent may have taken the card up since.</param>
    public static KeptWorktree? Remove(string repo, AgentWorktree w, Func<string, bool>? busy = null)
    {
        if (w.Locked) return new(w.Name, w.Card, "locked with git worktree lock");
        if (Busy(w, busy) is { } at) return at;
        if (WorkIn(w.Path, w.Branch) is { } work) return new(w.Name, w.Card, work) { HoldsWork = true };
        if (Held(w.Path)) return new(w.Name, w.Card, "in use: a program has a file open in it or is working there") { InUse = true };
        if (Busy(w, busy) is { } now) return now; // the checks above take a while: once more, right before git removes it
        // deleting a whole checkout takes a while on a busy disk: git deletes the folder first and forgets the worktree
        // after, so one ended between the two leaves git listing a folder that's gone, which prune then forgets
        var gone = CardTravel.Git(repo, RemoveWait, "-c", "core.longpaths=true", "worktree", "remove", w.Path);
        if (!Directory.Exists(w.Path))
        {
            ForgetGone(repo, w.Path);
            return null;
        }
        // git stopped partway (a file held after all) or refused: what's left without a .git is a leftover, deleted as far as it goes
        if (!File.Exists(Path.Combine(w.Path, ".git")))
            return DeleteTree(w.Path) ? null : new(w.Name, w.Card, "partly removed: a program holds the rest; Darg tries again later") { InUse = true };
        return new(w.Name, w.Card, gone.Code == 0 ? "git left it in place" : $"git wouldn't remove it: {CardTravel.FirstLine(gone.Output)}");
    }

    static KeptWorktree? Busy(AgentWorktree w, Func<string, bool>? busy) =>
        w.Card is { } card && busy?.Invoke(card) == true ? new(w.Name, card, $"an agent on {card} is still at it") : null;

    /// <summary>A card's agents are done with it (the last one forgotten): remove the card's worktrees in
    /// <paramref name="repo"/>, each unless it holds work or is in use, or <paramref name="busy"/> says an agent has taken
    /// the card up again.</summary>
    public static WorktreeSweep ForCard(string repo, string card, Func<string, bool>? busy = null)
    {
        var removed = new List<string>();
        var kept = new List<KeptWorktree>();
        if (!Directory.Exists(FolderOf(repo))) return WorktreeSweep.Nothing;
        foreach (var w in Registered(repo).Where(w => string.Equals(w.Card, card, StringComparison.OrdinalIgnoreCase) && !w.Name.Equals(LiveName, Cmp)))
        {
            if (Remove(repo, w, busy) is { } k) kept.Add(k); else removed.Add(w.Name);
        }
        return new(removed, kept, [], []);
    }

    /// <summary>The periodic clean-up: deletes leftovers, then removes each worktree named for a card that
    /// <paramref name="busy"/> says no agent here is on and that git has seen nothing done in for <paramref name="idle"/>,
    /// unless it holds work or is in use. A worktree with no card in its name (the live copy's, one a person made) is
    /// left alone.</summary>
    /// <param name="busy">Whether an agent here is still on the card (running, waiting on the person, or its session open).</param>
    public static WorktreeSweep Sweep(string repo, Func<string, bool> busy, TimeSpan? idle = null, TimeSpan? leftoverAge = null)
    {
        if (!Repo.IsGit(repo) || !Directory.Exists(FolderOf(repo))) return WorktreeSweep.Nothing;
        var deleted = new List<string>();
        var held = new List<string>();
        foreach (var dir in Leftovers(repo, leftoverAge))
            (DeleteTree(dir) ? deleted : held).Add(Path.GetFileName(dir));
        var removed = new List<string>();
        var kept = new List<KeptWorktree>();
        var quiet = DateTime.UtcNow - (idle ?? Idle);
        foreach (var w in Registered(repo))
        {
            if (w.Name.Equals(LiveName, Cmp)) continue;
            if (w.Card is not { } card) { kept.Add(new(w.Name, null, "no card in its name, so Darg leaves it to you")); continue; }
            if (busy(card)) { kept.Add(new(w.Name, card, $"an agent on {card} is still at it")); continue; }
            if (LastGit(w.Path) > quiet)
            {
                // still kept, but say so only when it holds work worth flagging
                if (WorkIn(w.Path, w.Branch) is { } work) kept.Add(new(w.Name, card, work) { HoldsWork = true });
                continue;
            }
            if (Remove(repo, w, busy) is { } k) kept.Add(k); else removed.Add(w.Name);
        }
        return new(removed, kept, deleted, held);
    }

    /// <summary>git still lists a worktree whose folder is gone (a removal ended between deleting the folder and forgetting
    /// it): drop that one entry, its folder under the repo's <c>.git/worktrees</c>. Never <c>git worktree prune</c>, which
    /// acts on every worktree of the repo, the project's <c>.darg</c> among them. Nothing is done while the folder exists.</summary>
    public static void ForgetGone(string repo, string tree)
    {
        if (Directory.Exists(tree)) return;
        var common = CardTravel.Git(repo, "rev-parse", "--git-common-dir").Output.Trim();
        if (common.Length == 0) return;
        var admin = Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(repo, common), "worktrees");
        if (!Directory.Exists(admin)) return;
        var want = Norm(Path.Combine(tree, ".git"));
        foreach (var entry in SafeDirs(admin))
        {
            try
            {
                var gitdir = Path.Combine(entry, "gitdir");
                if (!File.Exists(gitdir) || !Norm(File.ReadAllText(gitdir).Trim()).Equals(want, Cmp)) continue;
                DeleteTree(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The worktrees folder's size: every file under it (links not followed) and its folders.</summary>
    public static WorktreeSize Measure(string repo)
    {
        var folder = FolderOf(repo);
        if (!Directory.Exists(folder)) return new(0, 0);
        long bytes = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
        };
        try { foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", options)) bytes += f.Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(bytes, SafeDirs(folder).Count());
    }

    /// <summary>The warning for <paramref name="size"/> against <paramref name="limitGb"/> (0 or less: never), or null under it.</summary>
    public static string? Warning(WorktreeSize size, double limitGb) =>
        limitGb > 0 && size.Bytes > limitGb * (1L << 30)
            ? $"agent worktrees take {Bytes(size.Bytes)} in {size.Folders} {(size.Folders == 1 ? "folder" : "folders")}, over the {Bytes((long)(limitGb * (1L << 30)))} warning"
            : null;

    /// <summary>A size as people read it: 107 GB, 1.5 GB, 320 MB.</summary>
    public static string Bytes(long b) => b switch
    {
        >= 100L << 30 => FormattableString.Invariant($"{b / (double)(1L << 30):0} GB"),
        >= 1L << 30 => FormattableString.Invariant($"{b / (double)(1L << 30):0.#} GB"),
        >= 1L << 20 => FormattableString.Invariant($"{b / (double)(1L << 20):0} MB"),
        _ => FormattableString.Invariant($"{b / 1024.0:0} KB"),
    };

    /// <summary>Delete a folder as far as it goes: past any file that can't be deleted (unlike git, which stops at the
    /// first), read-only files too, links removed without following them. True when it is gone.</summary>
    public static bool DeleteTree(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists) return true;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { info.Delete(); return true; }
            foreach (var e in info.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                try
                {
                    if (e is DirectoryInfo d) { DeleteTree(d.FullName); continue; }
                    if (e.Attributes.HasFlag(FileAttributes.ReadOnly)) e.Attributes &= ~FileAttributes.ReadOnly;
                    e.Delete();
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
            info.Delete();
            return true;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return !Directory.Exists(dir); }
    }

    /// <summary>When git last did anything in the worktree: its own git folder's HEAD, index and log, and the folder itself.</summary>
    static DateTime LastGit(string tree)
    {
        var last = Directory.GetLastWriteTimeUtc(tree);
        try
        {
            var dotGit = Path.Combine(tree, ".git");
            if (!File.Exists(dotGit)) return last;
            var line = File.ReadLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
            if (line is null) return last;
            var admin = line[7..].Trim();
            if (!Path.IsPathRooted(admin)) admin = Path.GetFullPath(Path.Combine(tree, admin));
            foreach (var f in new[] { "HEAD", "index", Path.Combine("logs", "HEAD"), "ORIG_HEAD" })
                if (File.Exists(Path.Combine(admin, f)) && File.GetLastWriteTimeUtc(Path.Combine(admin, f)) is var t && t > last) last = t;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return last;
    }

    /// <summary>The newest change to a folder or what's directly in it.</summary>
    static DateTime LastChange(string dir)
    {
        var last = Directory.GetLastWriteTimeUtc(dir);
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                if (e.LastWriteTimeUtc > last) last = e.LastWriteTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return last;
    }

    static IEnumerable<string> SafeDirs(string folder)
    {
        try { return Directory.GetDirectories(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static string Norm(string path) => Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar)).TrimEnd(Path.DirectorySeparatorChar);

    static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
