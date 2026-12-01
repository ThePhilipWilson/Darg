using System.Text;

namespace Darg.Core;

/// <summary>How attaching a repo's <c>.darg</c> went (DAR-0002): whether it is on the <c>darg</c> branch now, a line saying
/// what happened or why not, and what the bring-in did with this machine's files: moved in (the branch didn't have them),
/// dropped as the same as the branch's, kept both sides of (differing), and left behind (couldn't move, so still in
/// <c>.darg.before-sync</c>).</summary>
public sealed record DargAttach(bool Ok, string Message, int Moved = 0, int Same = 0, int Kept = 0, int Left = 0)
{
    public static DargAttach Refused(string why) => new(false, why);
}

/// <summary>A repo's <c>.darg</c> as a linked worktree on an orphan <c>darg</c> branch (DAR-0002; the plan is
/// docs/design/darg-on-its-own-branch.md, "The branch"), so Darg's own files have a history of their own that Darg alone
/// commits, and code branches carry code only.
///
/// <see cref="Attach"/> does it once per repo: it refuses while the checked-out branch tracks anything under <c>.darg/</c>
/// (a checkout of such a branch is what deleted 210 cards); bases <c>darg</c> on the remote's when there is one, else makes
/// the orphan with plumbing (Apple's git may be older than <c>worktree add --orphan</c>); moves the plain folder aside to
/// <c>.darg.before-sync</c> in one rename (a file held open fails it whole, and nothing is touched); adds the worktree;
/// writes <c>.gitattributes</c>; and brings every file back in: one the branch lacks moves in, one with the same contents
/// is dropped, and one that differs keeps both sides through <see cref="SyncConflicts"/>. Run before anything opens
/// <c>.darg</c> (file watchers, the artifact server). Every git call goes through <see cref="GitRunner"/>.</summary>
public static class DargBranch
{
    public const string Branch = "darg";

    /// <summary>Where the plain folder waits while the worktree is made, beside <c>.darg</c>.</summary>
    public const string Aside = ".darg.before-sync";

    /// <summary>The branch's <c>.gitattributes</c>: a card written on Windows and one written on the Mac differ in more than
    /// their line endings, and pictures are never touched.</summary>
    public const string Attributes =
        "* text=auto eol=lf\n" +
        "*.png binary\n*.jpg binary\n*.jpeg binary\n*.gif binary\n*.webp binary\n*.bmp binary\n*.ico binary\n*.pdf binary\n";

    static readonly TimeSpan FetchTime = TimeSpan.FromMinutes(2);

    /// <summary>Whether the repo's <c>.darg</c> is a worktree with <c>darg</c> checked out.</summary>
    public static bool IsAttached(string repo)
    {
        var folder = Path.Combine(repo, ProjectData.FolderName);
        if (!File.Exists(Path.Combine(folder, ".git"))) return false;
        var head = GitRunner.Run(folder, "rev-parse", "--abbrev-ref", "HEAD");
        return head.Ok && head.Output.Trim() == Branch;
    }

    /// <summary>Why the checked-out branch stops <c>.darg</c> going onto its own branch, or null: it tracks files under
    /// <c>.darg/</c> (in its last commit or staged), and checking out a commit that tracks them overwrites them.</summary>
    public static string? TrackedBy(string repo)
    {
        var staged = GitRunner.Run(repo, "ls-files", "-z", "--", ProjectData.FolderName + "/");
        var committed = GitRunner.Run(repo, "ls-tree", "-r", "-z", "--name-only", "HEAD", "--", ProjectData.FolderName + "/");
        var files = Paths(staged).Union(Paths(committed)).ToList();
        if (files.Count == 0) return null;
        var branch = GitRunner.Run(repo, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim();
        var which = branch is "" or "HEAD" ? "The checked-out commit" : $"The checked-out branch {branch}";
        return $"{which} tracks {files.Count} file{(files.Count == 1 ? "" : "s")} under .darg/, so .darg can't go on a branch of its own: " +
               $"a checkout of a commit that tracks them overwrites them. Take them off it first with git rm -r --cached .darg " +
               "(the files stay on disk), commit that, and try again.";

        static IEnumerable<string> Paths(GitResult r) => r.Ok ? r.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>Puts the repo's <c>.darg</c> on the <c>darg</c> branch and brings its files in (see the class). <paramref
    /// name="remote"/> is the git remote whose <c>darg</c> to start from when it has one (null: none, make the orphan);
    /// <paramref name="machine"/> is this machine, recorded as the side of a conflict that was here; <paramref
    /// name="project"/> names the project in what it says. Run again after a stop part way, it carries on: an attached
    /// <c>.darg</c> with a <c>.darg.before-sync</c> beside it brings that in.</summary>
    public static DargAttach Attach(string repo, string? remote = null, MachineMark? machine = null, string? project = null)
    {
        repo = Path.GetFullPath(repo).TrimEnd('\\', '/');
        var name = project is { Length: > 0 } ? project : Path.GetFileName(repo);
        if (!Repo.IsGit(repo)) return DargAttach.Refused($"{repo} isn't a git repo, so {name}'s .darg can't go on a branch.");
        if (TrackedBy(repo) is { } tracked) return DargAttach.Refused(tracked);

        var folder = Path.Combine(repo, ProjectData.FolderName);
        var aside = Path.Combine(repo, Aside);
        var note = "";
        if (!IsAttached(repo))
        {
            if (File.Exists(Path.Combine(folder, ".git")))
                return DargAttach.Refused($"{folder} is already a git checkout, but not of the {Branch} branch, so it was left as it is.");
            if (Directory.Exists(folder) && Directory.Exists(aside))
                return DargAttach.Refused($"Both {folder} and {aside} are there, from an earlier try that stopped part way. " +
                                          $"Look through {Aside}, move anything it alone has into .darg, delete it, and try again.");

            var (made, why) = EnsureBranch(repo, remote);
            if (made is null) return DargAttach.Refused(why);
            note = why;

            var moved = false;
            if (Directory.Exists(folder))
            {
                try { Directory.Move(folder, aside); moved = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (made.Value) GitRunner.Run(repo, "branch", "-D", Branch);
                    return DargAttach.Refused($"Something holds a file in {name}'s .darg open (an agent writing a report, or another copy " +
                                              $"of Darg), so nothing was moved: {e.Message} Close it and try again.");
                }
                ProjectData.Exclude(repo, Aside);
            }
            ProjectData.Exclude(repo);

            var add = GitRunner.Run(repo, "worktree", "add", ProjectData.FolderName, Branch);
            if (!add.Ok)
            {
                if (moved)
                    try { Directory.Move(aside, folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return DargAttach.Refused($"git worktree add failed ({add.Text}), and {Aside} couldn't go back to .darg ({e.Message}): " +
                                                  $"{name}'s files are all in {aside}.");
                    }
                if (made.Value) GitRunner.Run(repo, "branch", "-D", Branch);
                return DargAttach.Refused($"git worktree add .darg {Branch} failed, so {name}'s .darg is as it was: {add.Text}");
            }
        }

        var attributes = Path.Combine(folder, ".gitattributes");
        if (!File.Exists(attributes)) File.WriteAllText(attributes, Attributes, new UTF8Encoding(false));

        var (movedIn, same, kept, left) = BringIn(aside, folder, machine);

        var brought = movedIn + kept;
        GitRunner.Run(folder, "add", "-A");
        var staged = GitRunner.Run(folder, "diff", "--cached", "--quiet");
        var committed = "";
        if (staged.Code == 1)
        {
            var message = brought > 0 ? $"Darg: brought in this machine's .darg, {brought} file{(brought == 1 ? "" : "s")}" : "Darg: .gitattributes";
            var commit = GitRunner.Run(folder, "commit", "-q", "-m", message);
            committed = commit.Ok ? "" : $" It couldn't be committed yet ({commit.Text}); the next sync commits it.";
        }

        var parts = new List<string>();
        if (movedIn > 0) parts.Add($"{movedIn} moved in");
        if (same > 0) parts.Add($"{same} the same as the branch's");
        if (kept > 0) parts.Add($"{kept} differing, both sides kept");
        if (left > 0) parts.Add($"{left} couldn't move and are still in {Aside}");
        var files = parts.Count > 0 ? " Files: " + string.Join(", ", parts) + "." : "";
        return new DargAttach(true, $"{name}'s .darg is on the {Branch} branch.{note}{files}{committed}", movedIn, same, kept, left);
    }

    /// <summary>The local <c>darg</c> branch, made if it isn't there: from the remote's when it has one, else an orphan whose
    /// one commit holds the empty tree. Answers whether this call made it (null when it couldn't, with why), and a note
    /// for the message.</summary>
    static (bool? Made, string Note) EnsureBranch(string repo, string? remote)
    {
        if (GitRunner.Run(repo, "rev-parse", "--verify", "--quiet", "refs/heads/" + Branch).Ok) return (false, "");

        var note = "";
        if (remote is { Length: > 0 })
        {
            var tracking = $"refs/remotes/{remote}/{Branch}";
            var fetch = GitRunner.Run(repo, FetchTime, "fetch", "--quiet", remote, $"+refs/heads/{Branch}:{tracking}");
            if (fetch.Ok)
            {
                var branch = GitRunner.Run(repo, "branch", "--quiet", Branch, tracking);
                return branch.Ok ? (true, $" It started from {remote}'s {Branch}.") : (null, $"git branch {Branch} {tracking} failed: {branch.Text}");
            }
            note = fetch.Text.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase)
                ? $" {remote} has no {Branch} branch yet, so it starts a new one."
                : $" {remote} couldn't be reached ({FirstLine(fetch.Text)}), so it starts a new one, which joins {remote}'s on the next sync.";
        }

        var tree = GitRunner.RunWithInput(repo, GitRunner.DefaultTimeout, "", "mktree");
        if (!tree.Ok) return (null, $"git mktree failed: {tree.Text}");
        var commit = GitRunner.Run(repo, "commit-tree", tree.Output.Trim(), "-m", "Darg: the darg branch, for Darg's own files");
        if (!commit.Ok) return (null, $"git commit-tree failed, so no {Branch} branch was made: {commit.Text}");
        var made = GitRunner.Run(repo, "branch", "--quiet", Branch, commit.Output.Trim());
        return made.Ok ? (true, note) : (null, $"git branch {Branch} failed: {made.Text}");
    }

    /// <summary>Every file of <paramref name="aside"/> into the worktree: one it lacks moves, one with the same contents is
    /// dropped, one that differs is kept on both sides (the branch's in the file, this machine's as <c>.mine</c>). The aside
    /// folder goes once it's empty; what couldn't move stays in it, counted as left.</summary>
    static (int Moved, int Same, int Kept, int Left) BringIn(string aside, string folder, MachineMark? machine)
    {
        if (!Directory.Exists(aside)) return (0, 0, 0, 0);
        var before = Directory.EnumerateFiles(aside, "*", SearchOption.AllDirectories).Count();
        int same = 0, kept = 0;
        ProjectData.MoveInto(aside, folder, (mine, there) =>
        {
            var ours = File.ReadAllBytes(mine);
            var theirs = File.ReadAllBytes(there);
            if (SameContent(ours, theirs)) { File.Delete(mine); same++; return true; }
            var path = Path.GetRelativePath(folder, there).Replace('\\', '/');
            SyncConflicts.Keep(folder, new SyncSides(path, new SyncSide(ours, machine), new SyncSide(theirs, null)));
            File.Delete(mine);
            kept++;
            return true;
        });
        var left = Directory.Exists(aside) ? Directory.EnumerateFiles(aside, "*", SearchOption.AllDirectories).Count() : 0;
        if (left == 0) DeleteEmpty(aside);
        return (before - same - kept - left, same, kept, left);
    }

    /// <summary>The same file: the same bytes, or text that differs only in line endings (git stores both as one under
    /// <see cref="Attributes"/>, so the branch's copy may be LF where this machine's is CRLF).</summary>
    public static bool SameContent(byte[] a, byte[] b)
    {
        if (a.AsSpan().SequenceEqual(b)) return true;
        if (IsBinary(a) || IsBinary(b)) return false;
        return Lf(a).AsSpan().SequenceEqual(Lf(b));

        static bool IsBinary(byte[] bytes) => bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0);
        static byte[] Lf(byte[] bytes)
        {
            var list = new List<byte>(bytes.Length);
            for (var i = 0; i < bytes.Length; i++)
                if (!(bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')) list.Add(bytes[i]);
            return [.. list];
        }
    }

    static void DeleteEmpty(string dir)
    {
        try
        {
            foreach (var sub in Directory.GetDirectories(dir)) DeleteEmpty(sub);
            ProjectData.TryDelete(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}
