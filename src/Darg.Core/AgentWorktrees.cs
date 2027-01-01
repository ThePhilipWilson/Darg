using System.Text.RegularExpressions;

namespace Darg.Core.Agents;

public sealed record AgentWorktree(string Path, string Name, string? Branch, bool Locked)
{
    public string? Card => AgentWorktrees.CardOf(Name);
}

public sealed record KeptWorktree(string Name, string? Card, string Why)
{
    public bool HoldsWork { get; init; }

    public bool InUse { get; init; }

    public string? Path { get; init; }

    public string? Branch { get; init; }

    public bool Idle { get; init; }

    public string Text => $"{Name}: {Why}";
}

public sealed record WorktreeSweep(IReadOnlyList<string> Removed, IReadOnlyList<KeptWorktree> Kept, IReadOnlyList<string> LeftoversDeleted,
    IReadOnlyList<string> LeftoversHeld)
{
    public static readonly WorktreeSweep Nothing = new([], [], [], []);
}

public sealed record WorktreeSize(long Bytes, int Folders);

public static partial class AgentWorktrees
{
    public const string Folder = ".claude/worktrees";

    public const int DefaultWarnGb = 20;

    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan LeftoverAge = TimeSpan.FromMinutes(10);

    const string LiveName = "live";

    internal static readonly TimeSpan RemoveWait = TimeSpan.FromMinutes(3);

    [GeneratedRegex(@"(?<![A-Za-z])(?<p>[A-Za-z]{1,5})-?(?<n>\d{4})(?!\d)")]
    private static partial Regex CardInName();

    public static string? CardOf(string name)
    {
        var m = CardInName().Matches(name).FirstOrDefault(m => !m.Groups["p"].Value.Equals("qa", StringComparison.OrdinalIgnoreCase))
                ?? CardInName().Match(name);
        return m.Success ? $"{m.Groups["p"].Value.ToUpperInvariant()}-{m.Groups["n"].Value}" : null;
    }

    public static string FolderOf(string repo) => Path.Combine(repo, ".claude", "worktrees");

    public static List<AgentWorktree> Registered(IFileStore files, string repo, bool includeMissing = false)
    {
        var list = new List<AgentWorktree>();
        if (!Repo.IsGit(repo)) return list;
        var root = Norm(FolderOf(repo)) + Path.DirectorySeparatorChar;
        string? path = null, branch = null;
        var locked = false;
        void Flush()
        {
            if (path is not null && Norm(path).StartsWith(root, Cmp) && Norm(path).Length > root.Length && (includeMissing || files.DirectoryExists(path)))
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

    public static List<string> Leftovers(IFileStore files, string repo, TimeSpan? age = null, TimeProvider? clock = null)
    {
        var folder = FolderOf(repo);
        if (!files.DirectoryExists(folder)) return [];
        var known = Registered(files, repo, includeMissing: true).Select(w => w.Path).ToList();
        var before = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime - (age ?? LeftoverAge);
        var list = new List<string>();
        foreach (var dir in SafeDirs(files, folder))
        {
            var path = Norm(dir);
            var inside = path + Path.DirectorySeparatorChar;
            if (known.Any(k => k.Equals(path, Cmp) || k.StartsWith(inside, Cmp)) || Path.GetFileName(path).Equals(LiveName, Cmp)) continue;
            if (files.Exists(Path.Combine(path, ".git")) || files.DirectoryExists(Path.Combine(path, ".git"))) continue;
            if (files.LatestWriteUtc(path) > before) continue;
            list.Add(path);
        }
        return list;
    }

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

    public static bool Held(IFileStore files, string tree)
    {
        if (!files.DirectoryExists(tree)) return false;
        var probe = tree.TrimEnd('/', '\\') + ".darg-check";
        if (!files.TryRenameFolder(tree, probe)) return true;
        for (var i = 0; ; i++)
        {
            if (files.TryRenameFolder(probe, tree)) return false;
            if (i >= 150) throw new IOException($"{probe} would not go back to {tree}");
            Thread.Sleep(200);
        }
    }

    public static KeptWorktree? Remove(IFileStore files, string repo, AgentWorktree w, Func<string, bool>? busy = null)
    {
        if (w.Locked) return new(w.Name, w.Card, "locked with git worktree lock");
        if (Busy(w, busy) is { } at) return at;
        if (WorkIn(w.Path, w.Branch) is { } work) return new(w.Name, w.Card, work) { HoldsWork = true, Path = w.Path, Branch = w.Branch };
        if (Held(files, w.Path)) return new(w.Name, w.Card, "in use: a program has a file open in it or is working there") { InUse = true };
        if (Busy(w, busy) is { } now) return now;
        var gone = CardTravel.Git(repo, RemoveWait, "-c", "core.longpaths=true", "worktree", "remove", w.Path);
        if (!files.DirectoryExists(w.Path))
        {
            ForgetGone(files, repo, w.Path);
            return null;
        }
        if (!files.Exists(Path.Combine(w.Path, ".git")))
            return files.ForceDeleteTree(w.Path) ? null : new(w.Name, w.Card, "partly removed: a program holds the rest; Darg tries again later") { InUse = true };
        return new(w.Name, w.Card, gone.Code == 0 ? "git left it in place" : $"git wouldn't remove it: {CardTravel.FirstLine(gone.Output)}");
    }

    static KeptWorktree? Busy(AgentWorktree w, Func<string, bool>? busy) =>
        w.Card is { } card && busy?.Invoke(card) == true ? new(w.Name, card, $"an agent on {card} is still at it") : null;

    public static WorktreeSweep ForCard(IFileStore files, string repo, string card, Func<string, bool>? busy = null)
    {
        var removed = new List<string>();
        var kept = new List<KeptWorktree>();
        if (!files.DirectoryExists(FolderOf(repo))) return WorktreeSweep.Nothing;
        foreach (var w in Registered(files, repo).Where(w => string.Equals(w.Card, card, StringComparison.OrdinalIgnoreCase) && !w.Name.Equals(LiveName, Cmp)))
        {
            if (Remove(files, repo, w, busy) is { } k) kept.Add(k); else removed.Add(w.Name);
        }
        return new(removed, kept, [], []);
    }

    public static WorktreeSweep Sweep(IFileStore files, string repo, Func<string, bool> busy, TimeSpan? idle = null, TimeSpan? leftoverAge = null, TimeProvider? clock = null)
    {
        if (!Repo.IsGit(repo) || !files.DirectoryExists(FolderOf(repo))) return WorktreeSweep.Nothing;
        var deleted = new List<string>();
        var held = new List<string>();
        foreach (var dir in Leftovers(files, repo, leftoverAge, clock))
            (files.ForceDeleteTree(dir) ? deleted : held).Add(Path.GetFileName(dir));
        var removed = new List<string>();
        var kept = new List<KeptWorktree>();
        var quiet = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime - (idle ?? Idle);
        foreach (var w in Registered(files, repo))
        {
            if (w.Name.Equals(LiveName, Cmp)) continue;
            if (w.Card is not { } card) { kept.Add(new(w.Name, null, "no card in its name, so Darg leaves it to you")); continue; }
            if (busy(card)) { kept.Add(new(w.Name, card, $"an agent on {card} is still at it")); continue; }
            if (LastGit(files, w.Path) > quiet)
            {
                if (WorkIn(w.Path, w.Branch) is { } work) kept.Add(new(w.Name, card, work) { HoldsWork = true });
                continue;
            }
            if (Remove(files, repo, w, busy) is { } k) kept.Add(k with { Idle = k.HoldsWork }); else removed.Add(w.Name);
        }
        return new(removed, kept, deleted, held);
    }

    public static void ForgetGone(IFileStore files, string repo, string tree)
    {
        if (files.DirectoryExists(tree)) return;
        var common = CardTravel.Git(repo, "rev-parse", "--git-common-dir").Output.Trim();
        if (common.Length == 0) return;
        var admin = Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(repo, common), "worktrees");
        if (!files.DirectoryExists(admin)) return;
        var want = Norm(Path.Combine(tree, ".git"));
        foreach (var entry in SafeDirs(files, admin))
        {
            try
            {
                var gitdir = Path.Combine(entry, "gitdir");
                if (!files.Exists(gitdir) || !Norm(files.ReadAllText(gitdir).Trim()).Equals(want, Cmp)) continue;
                files.ForceDeleteTree(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static WorktreeSize Measure(IFileStore files, string repo)
    {
        var folder = FolderOf(repo);
        if (!files.DirectoryExists(folder)) return new(0, 0);
        long bytes;
        try { bytes = files.TreeBytes(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { bytes = 0; }
        return new(bytes, SafeDirs(files, folder).Count());
    }

    public static string? Warning(WorktreeSize size, double limitGb) =>
        limitGb > 0 && size.Bytes > limitGb * (1L << 30)
            ? $"agent worktrees take {Bytes(size.Bytes)} in {size.Folders} {(size.Folders == 1 ? "folder" : "folders")}, over the {Bytes((long)(limitGb * (1L << 30)))} warning"
            : null;

    public static string Bytes(long b) => b switch
    {
        >= 100L << 30 => FormattableString.Invariant($"{b / (double)(1L << 30):0} GB"),
        >= 1L << 30 => FormattableString.Invariant($"{b / (double)(1L << 30):0.#} GB"),
        >= 1L << 20 => FormattableString.Invariant($"{b / (double)(1L << 20):0} MB"),
        _ => FormattableString.Invariant($"{b / 1024.0:0} KB"),
    };

    static DateTime LastGit(IFileStore files, string tree)
    {
        var last = files.FolderWriteUtc(tree);
        try
        {
            var dotGit = Path.Combine(tree, ".git");
            if (!files.Exists(dotGit)) return last;
            var line = files.ReadAllLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
            if (line is null) return last;
            var admin = line[7..].Trim();
            if (!Path.IsPathRooted(admin)) admin = Path.GetFullPath(Path.Combine(tree, admin));
            foreach (var f in new[] { "HEAD", "index", Path.Combine("logs", "HEAD"), "ORIG_HEAD" })
                if (files.Exists(Path.Combine(admin, f)) && files.LastWriteTime(Path.Combine(admin, f)).ToUniversalTime() is var t && t > last) last = t;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return last;
    }

    static IEnumerable<string> SafeDirs(IFileStore files, string folder)
    {
        try { return files.Folders(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static string Norm(string path) => Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar)).TrimEnd(Path.DirectorySeparatorChar);

    static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
