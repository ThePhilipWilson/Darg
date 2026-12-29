namespace Darg.Core.Sync;

public sealed record DargAttach(bool Ok, string Message, int Moved = 0, int Same = 0, int Kept = 0, int Left = 0)
{
    public static DargAttach Refused(string why) => new(false, why);

    public VaultMove? Vault { get; init; }
}

public sealed record VaultMove(bool Ok, string Message, int Copied = 0, int Same = 0, int Kept = 0, IReadOnlyList<string>? Renamed = null)
{
    public IReadOnlyList<string> RenamedFolders => Renamed ?? [];
}

public static class DargBranch
{
    public const string Branch = "darg";

    public const string Aside = ".darg.before-sync";

    public const string Attributes =
        "* text=auto eol=lf\n" +
        "*.png binary\n*.jpg binary\n*.jpeg binary\n*.gif binary\n*.webp binary\n*.bmp binary\n*.ico binary\n*.pdf binary\n";

    static readonly TimeSpan FetchTime = TimeSpan.FromMinutes(2);

    public static bool IsAttached(IFileStore files, string repo, GitClient? git = null)
    {
        git ??= GitRunner.Default;
        var folder = Path.Combine(repo, ProjectData.FolderName);
        if (!files.Exists(Path.Combine(folder, ".git"))) return false;
        var head = git.Run(folder, "rev-parse", "--abbrev-ref", "HEAD");
        return head.Ok && head.Output.Trim() == Branch;
    }

    public static string? TrackedBy(string repo, GitClient? git = null)
    {
        git ??= GitRunner.Default;
        var staged = git.Run(repo, "ls-files", "-z", "--", ProjectData.FolderName + "/");
        var committed = git.Run(repo, "ls-tree", "-r", "-z", "--name-only", "HEAD", "--", ProjectData.FolderName + "/");
        var files = Paths(staged).Union(Paths(committed)).ToList();
        if (files.Count == 0) return null;
        var branch = git.Run(repo, "rev-parse", "--abbrev-ref", "HEAD").Output.Trim();
        var which = branch is "" or "HEAD" ? "The checked-out commit" : $"The checked-out branch {branch}";
        return $"{which} tracks {files.Count} file{(files.Count == 1 ? "" : "s")} under .darg/, so .darg can't go on a branch of its own: " +
               $"a checkout of a commit that tracks them overwrites them. Take them off it first with git rm -r --cached .darg " +
               "(the files stay on disk), commit that, and try again.";

        static IEnumerable<string> Paths(GitResult r) => r.Ok ? r.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    public static DargAttach Attach(IFileStore files, string repo, string? remote = null, MachineMark? machine = null, string? project = null, GitClient? git = null)
    {
        git ??= GitRunner.Default;
        repo = Path.GetFullPath(repo).TrimEnd('\\', '/');
        var name = project is { Length: > 0 } ? project : Path.GetFileName(repo);
        if (!git.Git.IsRepo(repo)) return DargAttach.Refused($"{repo} isn't a git repo, so {name}'s .darg can't go on a branch.");
        if (TrackedBy(repo, git) is { } tracked) return DargAttach.Refused(tracked);

        var folder = Path.Combine(repo, ProjectData.FolderName);
        var aside = Path.Combine(repo, Aside);
        var note = "";
        if (!IsAttached(files, repo, git))
        {
            if (files.Exists(Path.Combine(folder, ".git")))
                return DargAttach.Refused($"{folder} is already a git checkout, but not of the {Branch} branch, so it was left as it is.");
            if (files.DirectoryExists(folder) && files.DirectoryExists(aside))
                return DargAttach.Refused($"Both {folder} and {aside} are there, from an earlier try that stopped part way. " +
                                          $"Look through {Aside}, move anything it alone has into .darg, delete it, and try again.");

            var (made, why) = EnsureBranch(repo, remote, git);
            if (made is null) return DargAttach.Refused(why);
            note = why;

            var moved = false;
            if (files.DirectoryExists(folder))
            {
                try { files.MoveFolder(folder, aside); moved = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (made.Value) git.Run(repo, "branch", "-D", Branch);
                    return DargAttach.Refused($"Something holds a file in {name}'s .darg open (an agent writing a report, or another copy " +
                                              $"of Darg), so nothing was moved: {e.Message} Close it and try again.");
                }
                ProjectData.Exclude(repo, Aside, files);
            }
            ProjectData.Exclude(repo, files: files);

            var add = git.Run(repo, "worktree", "add", ProjectData.FolderName, Branch);
            if (!add.Ok)
            {
                if (moved)
                    try { files.MoveFolder(aside, folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return DargAttach.Refused($"git worktree add failed ({add.Text}), and {Aside} couldn't go back to .darg ({e.Message}): " +
                                                  $"{name}'s files are all in {aside}.");
                    }
                if (made.Value) git.Run(repo, "branch", "-D", Branch);
                return DargAttach.Refused($"git worktree add .darg {Branch} failed, so {name}'s .darg is as it was: {add.Text}");
            }
        }

        var attributes = Path.Combine(folder, ".gitattributes");
        if (!files.Exists(attributes)) files.WriteAllText(attributes, Attributes);

        var (movedIn, same, kept, left) = BringIn(files, aside, folder, machine);

        var brought = movedIn + kept;
        git.Run(folder, "add", "-A");
        var staged = git.Run(folder, "diff", "--cached", "--quiet");
        var committed = "";
        if (staged.Code == 1)
        {
            var message = brought > 0 ? $"Darg: brought in this machine's .darg, {brought} file{(brought == 1 ? "" : "s")}" : "Darg: .gitattributes";
            var commit = git.Run(folder, "commit", "-q", "-m", message);
            committed = commit.Ok ? "" : $" It couldn't be committed yet ({commit.Text}); the next sync commits it.";
        }

        var parts = new List<string>();
        if (movedIn > 0) parts.Add($"{movedIn} moved in");
        if (same > 0) parts.Add($"{same} the same as the branch's");
        if (kept > 0) parts.Add($"{kept} differing, both sides kept");
        if (left > 0) parts.Add($"{left} couldn't move and are still in {Aside}");
        var listed = parts.Count > 0 ? " Files: " + string.Join(", ", parts) + "." : "";
        return new DargAttach(true, $"{name}'s .darg is on the {Branch} branch.{note}{listed}{committed}", movedIn, same, kept, left);
    }

    static (bool? Made, string Note) EnsureBranch(string repo, string? remote, GitClient git)
    {
        if (git.Run(repo, "rev-parse", "--verify", "--quiet", "refs/heads/" + Branch).Ok) return (false, "");

        var note = "";
        if (remote is { Length: > 0 })
        {
            var tracking = $"refs/remotes/{remote}/{Branch}";
            var fetch = git.Run(repo, FetchTime, "fetch", "--quiet", remote, $"+refs/heads/{Branch}:{tracking}");
            if (fetch.Ok)
            {
                var branch = git.Run(repo, "branch", "--quiet", Branch, tracking);
                return branch.Ok ? (true, $" It started from {remote}'s {Branch}.") : (null, $"git branch {Branch} {tracking} failed: {branch.Text}");
            }
            note = fetch.Text.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase)
                ? $" Its {remote} remote has no {Branch} branch yet, so this one starts it."
                : $" {remote} couldn't be reached ({FirstLine(fetch.Text)}), so it starts a new one, which joins {remote}'s on the next sync.";
        }

        var tree = git.RunWithInput(repo, GitRunner.DefaultTimeout, "", "mktree");
        if (!tree.Ok) return (null, $"git mktree failed: {tree.Text}");
        var commit = git.Run(repo, "commit-tree", tree.Output.Trim(), "-m", "Darg: the darg branch, for Darg's own files");
        if (!commit.Ok) return (null, $"git commit-tree failed, so no {Branch} branch was made: {commit.Text}");
        var made = git.Run(repo, "branch", "--quiet", Branch, commit.Output.Trim());
        return made.Ok ? (true, note) : (null, $"git branch {Branch} failed: {made.Text}");
    }

    static (int Moved, int Same, int Kept, int Left) BringIn(IFileStore files, string aside, string folder, MachineMark? machine)
    {
        if (!files.DirectoryExists(aside)) return (0, 0, 0, 0);
        var before = files.Files(aside, "*", true).Count;
        int same = 0, kept = 0;
        ProjectData.MoveInto(files, aside, folder, (mine, there) =>
        {
            var ours = files.ReadAllBytes(mine);
            var theirs = files.ReadAllBytes(there);
            if (SameContent(ours, theirs)) { files.Delete(mine); same++; return true; }
            var path = Path.GetRelativePath(folder, there).Replace('\\', '/');
            SyncConflicts.Keep(folder, new SyncSides(path, new SyncSide(ours, machine), new SyncSide(theirs, null)));
            files.Delete(mine);
            kept++;
            return true;
        });
        var left = files.DirectoryExists(aside) ? files.Files(aside, "*", true).Count : 0;
        if (left == 0) DeleteEmpty(files, aside);
        return (before - same - kept - left, same, kept, left);
    }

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

    public static string ShortPath(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var parts = trimmed.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 3) return trimmed;
        var sep = trimmed.Contains('\\') ? "\\" : "/";
        return "…" + sep + parts[^2] + sep + parts[^1];
    }

    public const string MovedMark = ".moved-to-repo";

    public static DargAttach AttachProject(IFileStore files, string instanceFolder, string projectId, string? home, string? remote = null, MachineMark? machine = null)
    {
        var p = FindProject(files, instanceFolder, projectId, out _);
        if (p is null) return DargAttach.Refused($"The instance lists no project {projectId}.");
        if (RepoHere(files, p) is not { } repo)
            return DargAttach.Refused($"{p.Name} has no repo on this machine, so its .darg can't go on a branch.");
        var attach = Attach(files, repo, remote, machine, p.Name);
        if (!attach.Ok) return attach;
        var vault = MoveVault(files, instanceFolder, projectId, home, machine);
        return attach with { Message = vault.Message.Length > 0 ? attach.Message + " " + vault.Message : attach.Message, Vault = vault };
    }

    public static VaultMove MoveVault(IFileStore files, string instanceFolder, string projectId, string? home, MachineMark? machine = null)
    {
        var p = FindProject(files, instanceFolder, projectId, out var config);
        if (p is null || config is null) return new VaultMove(false, $"The instance lists no project {projectId}.");
        if (RepoHere(files, p) is not { } repo)
            return new VaultMove(false, $"{p.Name} has no repo on this machine.");
        if (!IsAttached(files, repo)) return new VaultMove(false, $"{p.Name}'s .darg isn't on the {Branch} branch yet, so its boards stay where they are.");
        var darg = Path.Combine(repo, ProjectData.FolderName);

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
        var notesInBoards = notesFrom is not null && boardsFrom is not null && Inside(notesFrom, boardsFrom);
        var notes = notesInBoards ? null : Folder("notes", notesFrom, Path.Combine(darg, "notes"));
        if (notes is { } nt) { p.Notes = Slashes(nt); changed = true; }
        else if (boards is not null && notesWereDefault && notesFrom is not null && !notesInBoards && files.DirectoryExists(notesFrom))
        {
            p.Notes = Slashes(notesFrom);
            changed = true;
        }

        if (changed)
        {
            try { config.Save(instanceFolder, files); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new VaultMove(false, $"{p.Name}'s boards and notes were copied into .darg, but instance.json couldn't be saved ({e.Message}): " +
                                            $"the board still points at {string.Join(" and ", renamed)}, renamed with {MovedMark}; rename it back to use it.",
                    copied, same, kept, renamed);
            }
            if (boards is not null) ProjectData.Rewrite(files, instanceFolder, home, p.Id, boardsFrom!, boards);
            if (notes is not null) ProjectData.Rewrite(files, instanceFolder, home, p.Id, notesFrom!, notes);

            GitRunner.Default.Run(darg, "add", "-A");
            if (GitRunner.Default.Run(darg, "diff", "--cached", "--quiet").Code == 1)
            {
                var count = copied + kept;
                var commit = GitRunner.Default.Run(darg, "commit", "-q", "-m",
                    $"Darg: brought in the boards and notes from outside the repo, {count} file{(count == 1 ? "" : "s")}");
                if (!commit.Ok) said.Add($"They couldn't be committed yet ({commit.Text}); the next sync commits them.");
            }
        }

        return new VaultMove(ok, string.Join(" ", said), copied, same, kept, renamed);

        string? Folder(string what, string? from, string to)
        {
            if (from is null) return null;
            if (Inside(from, darg)) return null;
            if (p.Repos.Where(files.DirectoryExists).Any(r => Inside(from, Full(r)))) return null;
            var moved = from + MovedMark;
            var resuming = !files.DirectoryExists(from) && files.DirectoryExists(moved);
            if (!files.DirectoryExists(from) && !resuming) return null;
            if (Holds(config, p, from, what) is { } other)
            {
                said.Add($"{p.Name}'s {what} stay in {from}: {other}, so moving it would change that too.");
                ok = false;
                return null;
            }

            if (!resuming)
            {
                moved = Unused(files, moved);
                try { files.MoveFolder(from, moved); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    said.Add($"Something holds a file in {p.Name}'s {what} folder {from} open (Obsidian, a board app, an agent), so it " +
                             $"wasn't moved into .darg: {e.Message} Close it and sync again.");
                    ok = false;
                    return null;
                }
            }

            var result = CopyIn(files, moved, to, darg, machine);
            if (result.Failed is { } failed)
            {
                var back = "";
                try { files.MoveFolder(moved, from); }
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

    public static IReadOnlyList<(string What, string From)> VaultPlan(IFileStore files, string instanceFolder, string projectId)
    {
        var p = FindProject(files, instanceFolder, projectId, out var config);
        if (p is null || config is null || RepoHere(files, p) is not { } repo) return [];
        var darg = Path.Combine(repo, ProjectData.FolderName);
        var boards = p.Boards is { Length: > 0 } b ? Full(b) : null;
        var notes = p.NotesFolder() is { } n ? Full(n) : null;
        var list = new List<(string, string)>();
        if (Moves("boards", boards)) list.Add(("boards", boards!));
        if (!(notes is not null && boards is not null && Inside(notes, boards)) && Moves("notes", notes)) list.Add(("notes", notes!));
        return list;

        bool Moves(string what, string? from) =>
            from is not null && !Inside(from, darg) && !p.Repos.Where(files.DirectoryExists).Any(r => Inside(from, Full(r)))
            && (files.DirectoryExists(from) || files.DirectoryExists(from + MovedMark)) && Holds(config, p, from, what) is null;
    }

    static string? RepoHere(IFileStore files, ProjectConfig p) =>
        p.Repos.FirstOrDefault(files.DirectoryExists) is { } r ? Path.GetFullPath(r).TrimEnd('\\', '/') : null;

    static ProjectConfig? FindProject(IFileStore files, string instanceFolder, string projectId, out InstanceConfig? config)
    {
        try { config = InstanceConfig.Load(instanceFolder, files); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { config = null; return null; }
        return config.Projects.FirstOrDefault(x => string.Equals(x.Id, projectId, StringComparison.OrdinalIgnoreCase));
    }

    static string? Holds(InstanceConfig config, ProjectConfig p, string folder, string what)
    {
        foreach (var q in config.Projects)
        {
            var mine = ReferenceEquals(q, p);
            var named = new List<(string What, string? Path, bool Around)> { ("docs", q.Docs, false) };
            if (!mine) { named.Add(("boards", q.Boards, true)); named.Add(("notes", q.NotesFolder(), true)); }
            else if (what != "boards") named.Add(("boards", q.Boards, false));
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

    static CopyResult CopyIn(IFileStore files, string from, string to, string darg, MachineMark? machine)
    {
        var made = new List<string>();
        var checks = new List<(string Source, string Landed, bool Exact)>();
        int same = 0, kept = 0;
        try
        {
            foreach (var dir in AllFolders(files, from))
                files.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            files.CreateDirectory(to);
            foreach (var file in files.Files(from, "*", true))
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, file));
                if (!files.Exists(dest))
                {
                    files.Copy(file, dest);
                    made.Add(dest);
                    checks.Add((file, dest, true));
                    continue;
                }
                var ours = files.ReadAllBytes(file);
                var theirs = files.ReadAllBytes(dest);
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
                var a = files.ReadAllBytes(source);
                var b = files.Exists(landed) ? files.ReadAllBytes(landed) : null;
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
                try { files.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (files.DirectoryExists(to)) DeleteEmpty(files, to);
            return new CopyResult(0, 0, 0, why);
        }
    }

    static string Unused(IFileStore files, string path)
    {
        if (!files.DirectoryExists(path) && !files.Exists(path)) return path;
        var n = 2;
        while (files.DirectoryExists($"{path}.{n}") || files.Exists($"{path}.{n}")) n++;
        return $"{path}.{n}";
    }

    static string Full(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');

    static string Slashes(string path) => path.Replace('\\', '/');

    static bool Inside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static IEnumerable<string> AllFolders(IFileStore files, string root) =>
        files.Folders(root).SelectMany(d => AllFolders(files, d).Prepend(d));

    static void DeleteEmpty(IFileStore files, string dir)
    {
        try
        {
            foreach (var sub in files.Folders(dir)) DeleteEmpty(files, sub);
            ProjectData.TryDelete(files, dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}
