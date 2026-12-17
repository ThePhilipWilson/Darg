using System.Text;

namespace Darg.Core.Sync;

/// <summary>How attaching a repo's <c>.darg</c> went (DAR-0002): whether it is on the <c>darg</c> branch now, a line saying
/// what happened or why not, and what the bring-in did with this machine's files: moved in (the branch didn't have them),
/// dropped as the same as the branch's, kept both sides of (differing), and left behind (couldn't move, so still in
/// <c>.darg.before-sync</c>).</summary>
public sealed record DargAttach(bool Ok, string Message, int Moved = 0, int Same = 0, int Kept = 0, int Left = 0)
{
    public static DargAttach Refused(string why) => new(false, why);

    /// <summary>What moving the project's vault boards and notes in did (DAR-0009), when <see cref="DargBranch.AttachProject"/>
    /// ran it; null from <see cref="DargBranch.Attach"/>, which knows only the repo.</summary>
    public VaultMove? Vault { get; init; }
}

/// <summary>How moving a project's boards and notes from outside its repo (the vault) into <c>.darg</c> went (DAR-0009):
/// whether every folder that should have moved did, a line saying so, the files copied in, dropped as the same as what
/// <c>.darg</c> had, and kept on both sides (a differing file at the same path), and the folders renamed to
/// <c>&lt;folder&gt;.moved-to-repo</c>.</summary>
public sealed record VaultMove(bool Ok, string Message, int Copied = 0, int Same = 0, int Kept = 0, IReadOnlyList<string>? Renamed = null)
{
    public IReadOnlyList<string> RenamedFolders => Renamed ?? [];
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
        var head = GitRunner.Default.Run(folder, "rev-parse", "--abbrev-ref", "HEAD");
        return head.Ok && head.Output.Trim() == Branch;
    }

    /// <summary>Why the checked-out branch stops <c>.darg</c> going onto its own branch, or null: it tracks files under
    /// <c>.darg/</c> (in its last commit or staged), and checking out a commit that tracks them overwrites them.</summary>
    public static string? TrackedBy(string repo)
    {
        var staged = GitRunner.Default.Run(repo, "ls-files", "-z", "--", ProjectData.FolderName + "/");
        var committed = GitRunner.Default.Run(repo, "ls-tree", "-r", "-z", "--name-only", "HEAD", "--", ProjectData.FolderName + "/");
        var files = Paths(staged).Union(Paths(committed)).ToList();
        if (files.Count == 0) return null;
        var branch = GitRunner.Default.Run(repo, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim();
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
                    if (made.Value) GitRunner.Default.Run(repo, "branch", "-D", Branch);
                    return DargAttach.Refused($"Something holds a file in {name}'s .darg open (an agent writing a report, or another copy " +
                                              $"of Darg), so nothing was moved: {e.Message} Close it and try again.");
                }
                ProjectData.Exclude(repo, Aside);
            }
            ProjectData.Exclude(repo);

            var add = GitRunner.Default.Run(repo, "worktree", "add", ProjectData.FolderName, Branch);
            if (!add.Ok)
            {
                if (moved)
                    try { Directory.Move(aside, folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return DargAttach.Refused($"git worktree add failed ({add.Text}), and {Aside} couldn't go back to .darg ({e.Message}): " +
                                                  $"{name}'s files are all in {aside}.");
                    }
                if (made.Value) GitRunner.Default.Run(repo, "branch", "-D", Branch);
                return DargAttach.Refused($"git worktree add .darg {Branch} failed, so {name}'s .darg is as it was: {add.Text}");
            }
        }

        var attributes = Path.Combine(folder, ".gitattributes");
        if (!File.Exists(attributes)) File.WriteAllText(attributes, Attributes, new UTF8Encoding(false));

        var (movedIn, same, kept, left) = BringIn(aside, folder, machine);

        var brought = movedIn + kept;
        GitRunner.Default.Run(folder, "add", "-A");
        var staged = GitRunner.Default.Run(folder, "diff", "--cached", "--quiet");
        var committed = "";
        if (staged.Code == 1)
        {
            var message = brought > 0 ? $"Darg: brought in this machine's .darg, {brought} file{(brought == 1 ? "" : "s")}" : "Darg: .gitattributes";
            var commit = GitRunner.Default.Run(folder, "commit", "-q", "-m", message);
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
        if (GitRunner.Default.Run(repo, "rev-parse", "--verify", "--quiet", "refs/heads/" + Branch).Ok) return (false, "");

        var note = "";
        if (remote is { Length: > 0 })
        {
            var tracking = $"refs/remotes/{remote}/{Branch}";
            var fetch = GitRunner.Default.Run(repo, FetchTime, "fetch", "--quiet", remote, $"+refs/heads/{Branch}:{tracking}");
            if (fetch.Ok)
            {
                var branch = GitRunner.Default.Run(repo, "branch", "--quiet", Branch, tracking);
                return branch.Ok ? (true, $" It started from {remote}'s {Branch}.") : (null, $"git branch {Branch} {tracking} failed: {branch.Text}");
            }
            note = fetch.Text.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase)
                ? $" Its {remote} remote has no {Branch} branch yet, so this one starts it."
                : $" {remote} couldn't be reached ({FirstLine(fetch.Text)}), so it starts a new one, which joins {remote}'s on the next sync.";
        }

        var tree = GitRunner.Default.RunWithInput(repo, GitRunner.DefaultTimeout, "", "mktree");
        if (!tree.Ok) return (null, $"git mktree failed: {tree.Text}");
        var commit = GitRunner.Default.Run(repo, "commit-tree", tree.Output.Trim(), "-m", "Darg: the darg branch, for Darg's own files");
        if (!commit.Ok) return (null, $"git commit-tree failed, so no {Branch} branch was made: {commit.Text}");
        var made = GitRunner.Default.Run(repo, "branch", "--quiet", Branch, commit.Output.Trim());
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

    /// <summary>A folder as the footer says it: its last two parts after an ellipsis (<c>…\Proj\tasks</c>), the whole path
    /// when it has no more than three parts. A full vault path wrapped the first sync's confirm and result over several lines.</summary>
    public static string ShortPath(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var parts = trimmed.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 3) return trimmed;
        var sep = trimmed.Contains('\\') ? "\\" : "/";
        return "…" + sep + parts[^2] + sep + parts[^1];
    }

    /// <summary>The mark a vault folder gets once its files are in <c>.darg</c>: renamed, never deleted, so nothing is lost
    /// if the copy was wrong.</summary>
    public const string MovedMark = ".moved-to-repo";

    /// <summary>A project's first sync (DAR-0009): <see cref="Attach"/> on its first repo here, then <see cref="MoveVault"/>,
    /// so boards and notes set outside the repo come onto the branch with everything else.</summary>
    public static DargAttach AttachProject(string instanceFolder, string projectId, string? home, string? remote = null, MachineMark? machine = null)
    {
        var p = FindProject(instanceFolder, projectId, out _);
        if (p is null) return DargAttach.Refused($"The instance lists no project {projectId}.");
        if (ProjectData.RepoOf(projectId, instanceFolder) is not { } repo)
            return DargAttach.Refused($"{p.Name} has no repo on this machine, so its .darg can't go on a branch.");
        var attach = Attach(repo, remote, machine, p.Name);
        if (!attach.Ok) return attach;
        var vault = MoveVault(instanceFolder, projectId, home, machine);
        return attach with { Message = vault.Message.Length > 0 ? attach.Message + " " + vault.Message : attach.Message, Vault = vault };
    }

    /// <summary>Moves the project's boards and notes folders, when set outside its repos (the vault), into its attached
    /// <c>.darg</c> as <c>tasks</c> and <c>notes</c> (DAR-0009; the plan's Question about vault boards). Each folder is first
    /// renamed to <c>&lt;folder&gt;.moved-to-repo</c> (one rename, so a file held open fails it whole and nothing is touched),
    /// then copied in file by file: one <c>.darg</c> lacks is copied, one with the same contents (<see cref="SameContent"/>) is
    /// dropped, and one that differs keeps both sides through <see cref="SyncConflicts"/> (<c>.darg</c>'s in the file, the
    /// vault's beside it as <c>.mine</c>). Every file is then read back and compared with the vault's; any that doesn't match
    /// undoes that folder's copies and renames it back. Only then is the config repointed (and saved agents' paths with it),
    /// and the files committed on the branch. A folder already in <c>.darg</c>, inside one of the project's repos (committed
    /// with its code), not on this machine, or holding another configured folder (another project's boards, the docs) stays
    /// where it is. Run again after a stop part way, it carries on from the renamed folder.</summary>
    public static VaultMove MoveVault(string instanceFolder, string projectId, string? home, MachineMark? machine = null)
    {
        var p = FindProject(instanceFolder, projectId, out var config);
        if (p is null || config is null) return new VaultMove(false, $"The instance lists no project {projectId}.");
        if (ProjectData.RepoOf(projectId, instanceFolder) is not { } repo)
            return new VaultMove(false, $"{p.Name} has no repo on this machine.");
        if (!IsAttached(repo)) return new VaultMove(false, $"{p.Name}'s .darg isn't on the {Branch} branch yet, so its boards stay where they are.");
        var darg = Path.Combine(repo, ProjectData.FolderName);

        // the notes' default follows the boards folder, so read both before either moves
        var boardsFrom = p.Boards is { Length: > 0 } b ? Full(b) : null;
        var notesFrom = p.NotesFolder() is { } n ? Full(n) : null;
        var notesWereDefault = p.Notes is null;

        int copied = 0, same = 0, kept = 0;
        var renamed = new List<string>();
        var said = new List<string>();
        var ok = true;
        var changed = false;

        var boards = Folder("boards", boardsFrom, Path.Combine(darg, "tasks"));
        if (boards is { } bt) { p.Boards = Slashes(bt); changed = true; }
        // notes inside the boards folder came along with it
        var notesInBoards = notesFrom is not null && boardsFrom is not null && Inside(notesFrom, boardsFrom);
        var notes = notesInBoards ? null : Folder("notes", notesFrom, Path.Combine(darg, "notes"));
        if (notes is { } nt) { p.Notes = Slashes(nt); changed = true; }
        else if (boards is not null && notesWereDefault && notesFrom is not null && !notesInBoards && Directory.Exists(notesFrom))
        {
            // the boards moved but the notes couldn't: keep the wall where it is rather than let its default follow the boards
            p.Notes = Slashes(notesFrom);
            changed = true;
        }

        if (changed)
        {
            try { config.Save(instanceFolder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new VaultMove(false, $"{p.Name}'s boards and notes were copied into .darg, but instance.json couldn't be saved ({e.Message}): " +
                                            $"the board still points at {string.Join(" and ", renamed)}, renamed with {MovedMark}; rename it back to use it.",
                    copied, same, kept, renamed);
            }
            if (boards is not null) ProjectData.Rewrite(instanceFolder, home, p.Id, boardsFrom!, boards);
            if (notes is not null) ProjectData.Rewrite(instanceFolder, home, p.Id, notesFrom!, notes);

            GitRunner.Default.Run(darg, "add", "-A");
            if (GitRunner.Default.Run(darg, "diff", "--cached", "--quiet").Code == 1)
            {
                var files = copied + kept;
                var commit = GitRunner.Default.Run(darg, "commit", "-q", "-m",
                    $"Darg: brought in the boards and notes from outside the repo, {files} file{(files == 1 ? "" : "s")}");
                if (!commit.Ok) said.Add($"They couldn't be committed yet ({commit.Text}); the next sync commits them.");
            }
        }

        return new VaultMove(ok, string.Join(" ", said), copied, same, kept, renamed);

        // one folder in: its new place, or null when it stays (with why in said, and ok false if it should have moved)
        string? Folder(string what, string? from, string to)
        {
            if (from is null) return null;
            if (Inside(from, darg)) return null; // already in .darg
            if (p.Repos.Where(Directory.Exists).Any(r => Inside(from, Full(r)))) return null; // committed with the code: not ours to move
            var moved = from + MovedMark;
            var resuming = !Directory.Exists(from) && Directory.Exists(moved);
            if (!Directory.Exists(from) && !resuming) return null; // set to a folder that isn't on this machine
            if (Holds(config, p, from, what) is { } other)
            {
                said.Add($"{p.Name}'s {what} stay in {from}: {other}, so moving it would change that too.");
                ok = false;
                return null;
            }

            if (!resuming)
            {
                moved = Unused(moved);
                try { Directory.Move(from, moved); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    said.Add($"Something holds a file in {p.Name}'s {what} folder {from} open (Obsidian, a board app, an agent), so it " +
                             $"wasn't moved into .darg: {e.Message} Close it and sync again.");
                    ok = false;
                    return null;
                }
            }

            var result = CopyIn(moved, to, darg, machine);
            if (result.Failed is { } failed)
            {
                var back = "";
                try { Directory.Move(moved, from); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { back = $" It couldn't be renamed back ({e.Message}), so it is still {moved}."; }
                said.Add($"{p.Name}'s {what} weren't moved into .darg: {failed} The copies were taken out again and the board still reads {from}.{back}");
                ok = false;
                return null;
            }
            copied += result.Copied; same += result.Same; kept += result.Kept;
            renamed.Add(moved);
            var parts = new List<string> { $"{result.Copied} copied" };
            if (result.Same > 0) parts.Add($"{result.Same} already there");
            if (result.Kept > 0) parts.Add($"{result.Kept} differing from .darg's, both kept");
            said.Add($"Moved {p.Name}'s {what} from {ShortPath(from)} into .darg ({string.Join(", ", parts)}); the old folder is kept as {Path.GetFileName(moved)}.");
            return Full(to);
        }
    }

    /// <summary>What <see cref="MoveVault"/> would move, for the first Sync now's confirm (DAR-0006): each of the project's
    /// boards and notes folders that is on this machine, outside its repos and <c>.darg</c>, and holds nothing else the
    /// config names, as ("boards" or "notes", the folder). Moves nothing.</summary>
    public static IReadOnlyList<(string What, string From)> VaultPlan(string instanceFolder, string projectId)
    {
        var p = FindProject(instanceFolder, projectId, out var config);
        if (p is null || config is null || ProjectData.RepoOf(projectId, instanceFolder) is not { } repo) return [];
        var darg = Path.Combine(repo, ProjectData.FolderName);
        var boards = p.Boards is { Length: > 0 } b ? Full(b) : null;
        var notes = p.NotesFolder() is { } n ? Full(n) : null;
        var list = new List<(string, string)>();
        if (Moves("boards", boards)) list.Add(("boards", boards!));
        if (!(notes is not null && boards is not null && Inside(notes, boards)) && Moves("notes", notes)) list.Add(("notes", notes!));
        return list;

        bool Moves(string what, string? from) =>
            from is not null && !Inside(from, darg) && !p.Repos.Where(Directory.Exists).Any(r => Inside(from, Full(r)))
            && (Directory.Exists(from) || Directory.Exists(from + MovedMark)) && Holds(config, p, from, what) is null;
    }

    static ProjectConfig? FindProject(string instanceFolder, string projectId, out InstanceConfig? config)
    {
        try { config = InstanceConfig.Load(instanceFolder); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { config = null; return null; }
        return config.Projects.FirstOrDefault(x => string.Equals(x.Id, projectId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What else renaming a folder would move, as another part of the config names it: a folder inside it (any
    /// project's docs, repos or plugins, another project's boards or notes, its own boards when the notes move), or one
    /// it is inside that belongs to another project (its boards, notes or a repo). Null when nothing.</summary>
    static string? Holds(InstanceConfig config, ProjectConfig p, string folder, string what)
    {
        foreach (var q in config.Projects)
        {
            var mine = ReferenceEquals(q, p);
            var named = new List<(string What, string? Path, bool Around)> { ("docs", q.Docs, false) };
            if (!mine) { named.Add(("boards", q.Boards, true)); named.Add(("notes", q.NotesFolder(), true)); }
            else if (what != "boards") named.Add(("boards", q.Boards, false)); // its own notes inside its boards come along
            named.AddRange(q.Repos.Select(r => ("repo", (string?)r, !mine)));
            named.AddRange((q.Plugins ?? []).Select(x => ("plugin", (string?)x, false)));
            foreach (var (kind, path, around) in named)
            {
                if (path is not { Length: > 0 }) continue;
                var full = Full(path);
                if (Inside(full, folder)) return mine ? $"it holds its {kind}" : $"it holds {q.Name}'s {kind}";
                if (around && Inside(folder, full)) return $"it is inside {q.Name}'s {kind}, {full}";
            }
        }
        return null;
    }

    sealed record CopyResult(int Copied, int Same, int Kept, string? Failed);

    /// <summary>Every file of <paramref name="from"/> into <paramref name="to"/> (inside the <c>.darg</c> worktree <paramref
    /// name="darg"/>), then each read back and compared. On a failure the files this call copied are deleted again (a
    /// conflict's <c>.mine</c> copy holds the vault's bytes, so it stays).</summary>
    static CopyResult CopyIn(string from, string to, string darg, MachineMark? machine)
    {
        var made = new List<string>();
        var checks = new List<(string Source, string Landed, bool Exact)>();
        int same = 0, kept = 0;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, file));
                if (!File.Exists(dest))
                {
                    File.Copy(file, dest);
                    made.Add(dest);
                    checks.Add((file, dest, true));
                    continue;
                }
                var ours = File.ReadAllBytes(file);
                var theirs = File.ReadAllBytes(dest);
                if (SameContent(ours, theirs)) { same++; checks.Add((file, dest, false)); continue; }
                var path = Path.GetRelativePath(darg, dest).Replace('\\', '/');
                var row = SyncConflicts.Keep(darg, new SyncSides(path, new SyncSide(ours, machine), new SyncSide(theirs, null)));
                var mine = row?.MineFiles.LastOrDefault();
                if (mine is null) return Undo($"{file} couldn't be kept beside .darg's {path}.");
                checks.Add((file, Path.Combine(darg, mine), true));
                kept++;
            }
            foreach (var (source, landed, exact) in checks)
            {
                var a = File.ReadAllBytes(source);
                var b = File.Exists(landed) ? File.ReadAllBytes(landed) : null;
                if (b is null || (exact ? !a.AsSpan().SequenceEqual(b) : !SameContent(a, b)))
                    return Undo($"{Path.GetRelativePath(from, source)} didn't arrive with the same bytes.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Undo($"copying failed: {e.Message}");
        }
        return new CopyResult(made.Count, same, kept, null);

        CopyResult Undo(string why)
        {
            foreach (var f in made)
                try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (Directory.Exists(to)) DeleteEmpty(to);
            return new CopyResult(0, 0, 0, why);
        }
    }

    static string Unused(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return path;
        var n = 2;
        while (Directory.Exists($"{path}.{n}") || File.Exists($"{path}.{n}")) n++;
        return $"{path}.{n}";
    }

    static string Full(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');

    static string Slashes(string path) => path.Replace('\\', '/');

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    static bool Inside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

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
