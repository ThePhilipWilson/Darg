using System.Globalization;
using System.Text;

namespace Darg.Core.Git;

/// <summary>A repo's state as git reports it: branch, how far it is from its upstream, and changed files
/// (repo-relative path, forward slashes, to the two-letter porcelain code). <see cref="Upstream"/> is the branch it
/// tracks (<c>origin/main</c>), null when it tracks none; <see cref="Detached"/> is a HEAD on no branch.</summary>
public sealed record RepoStatus(string Branch, int Ahead, int Behind, IReadOnlyDictionary<string, string> Changed, string? Upstream = null)
{
    public static readonly RepoStatus None = new("", 0, 0, new Dictionary<string, string>());

    public bool Detached => Branch.StartsWith("HEAD (no branch)", StringComparison.Ordinal);
}

/// <summary>A commit as the Home page lists it: short hash, subject line, author, when.</summary>
public sealed record Commit(string Hash, string Subject, string Author, DateTimeOffset When);

/// <summary>What a git call that talks to a remote said: its exit code, stdout, stderr, and whether it was ended for
/// taking too long (<see cref="Repo.Talk"/>).</summary>
public sealed record GitReply(int Code, string Output, string Error, bool TimedOut = false);

/// <summary>Reading a repo for the code view: its files (git's own list, so ignored folders stay out)
/// and its status. Nothing here changes a repo; <see cref="Push"/> sends a branch to a remote.</summary>
public static class Repo
{
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "bin", "obj", "node_modules", "Library", "Temp", "Logs", ".vs", ".idea", "__pycache__" };

    public static bool IsGit(string root) => Directory.Exists(Path.Combine(root, ".git")) || File.Exists(Path.Combine(root, ".git"));

    /// <summary>Repo-relative paths with forward slashes: tracked files plus untracked ones git doesn't
    /// ignore. Outside git, a walk that leaves out the usual build and cache folders.</summary>
    public static List<string> Files(string root, int max = 200_000)
    {
        if (IsGit(root))
        {
            var (code, output) = Git(root, "ls-files", "--cached", "--others", "--exclude-standard", "-z");
            if (code == 0)
                return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct().Take(max).ToList();
        }
        var list = new List<string>();
        var stack = new Stack<string>([root]);
        while (stack.Count > 0 && list.Count < max)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var d in Directory.GetDirectories(dir))
                    if (!Skip.Contains(Path.GetFileName(d))) stack.Push(d);
                list.AddRange(Directory.GetFiles(dir).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')));
            }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    public static RepoStatus Status(string root, IGit git)
    {
        if (!IsGit(root)) return RepoStatus.None;
        var (code, output) = Git(git, root, "status", "--porcelain=v1", "-b", "-z", "--untracked-files=all");
        return code == 0 ? ParseStatus(output) : RepoStatus.None;
    }

    /// <summary>`git status --porcelain=v1 -b -z` output, parsed.</summary>
    public static RepoStatus ParseStatus(string output)
    {
        var entries = output.Split('\0');
        string branch = ""; string? upstream = null; int ahead = 0, behind = 0;
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Length < 3) continue;
            if (e.StartsWith("## ", StringComparison.Ordinal))
            {
                var head = e[3..];
                var dots = head.IndexOf("...", StringComparison.Ordinal);
                var bracket = head.IndexOf(" [", StringComparison.Ordinal);
                branch = dots >= 0 ? head[..dots] : bracket >= 0 ? head[..bracket] : head;
                if (dots >= 0) upstream = bracket > dots ? head[(dots + 3)..bracket] : head[(dots + 3)..];
                if (branch.StartsWith("No commits yet on ", StringComparison.Ordinal)) branch = branch["No commits yet on ".Length..];
                if (bracket >= 0)
                    foreach (var part in head[(bracket + 2)..].TrimEnd(']').Split(", "))
                    {
                        if (part.StartsWith("ahead ", StringComparison.Ordinal)) ahead = int.TryParse(part[6..], out var a) ? a : 0;
                        if (part.StartsWith("behind ", StringComparison.Ordinal)) behind = int.TryParse(part[7..], out var b) ? b : 0;
                    }
                continue;
            }
            var xy = e[..2];
            changed[e[3..]] = xy;
            if (xy[0] is 'R' or 'C') i++; // a rename's old path follows; skip it
        }
        return new RepoStatus(branch, ahead, behind, changed, upstream);
    }

    /// <summary>The last commits on the checked-out branch, newest first; none outside git or in a repo without any.</summary>
    public static List<Commit> Log(string root, IGit git, int count = 5)
    {
        if (!IsGit(root)) return [];
        var (code, output) = Git(git, root, "log", $"-n{count}", "--format=%h%x1f%s%x1f%an%x1f%cI%x1e");
        return code == 0 ? ParseLog(output) : [];
    }

    /// <summary>`git log --format=%h%x1f%s%x1f%an%x1f%cI%x1e` output, parsed.</summary>
    public static List<Commit> ParseLog(string output)
    {
        var list = new List<Commit>();
        foreach (var record in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = record.Split('\x1f');
            if (f.Length < 4 || !DateTimeOffset.TryParse(f[3], CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) continue;
            list.Add(new Commit(f[0], f[1], f[2], when));
        }
        return list;
    }

    /// <summary>A file's text for viewing, or null with a reason when it's binary or too big.</summary>
    public static (string? Text, string Why) Read(string path, long maxBytes = 2_000_000)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return (null, "The file isn't there any more.");
        if (info.Length > maxBytes) return (null, $"{info.Length / 1024:N0} KB is too big to show here.");
        var bytes = File.ReadAllBytes(path);
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0)) return (null, "A binary file.");
        return (Encoding.UTF8.GetString(bytes).TrimStart('﻿'), "");
    }

    /// <summary>The repo's remotes by name (<c>origin</c>, <c>darg</c>); none outside git or with no remote.</summary>
    public static List<string> Remotes(string root)
    {
        if (!IsGit(root)) return [];
        var (code, output) = Git(root, "remote");
        return code == 0 ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : [];
    }

    /// <summary>How many commits on local branch <paramref name="branch"/> no remote has (as last fetched): 0 once every one
    /// is pushed somewhere, a merged-and-pushed branch included; null when there is no such branch or no git.</summary>
    public static int? Unpushed(string root, string branch, IGit git)
    {
        if (!IsGit(root) || string.IsNullOrWhiteSpace(branch)) return null;
        var (code, output) = Git(git, root, "rev-list", "--count", $"refs/heads/{branch}", "--not", "--remotes");
        return code == 0 && int.TryParse(output.Trim(), out var n) ? n : null;
    }

    /// <summary>The newest commit two revisions share (<c>git merge-base</c>), or null when they share none (unrelated
    /// histories), either isn't there, or there is no git. Blocking: call it off the UI thread.</summary>
    public static string? MergeBase(string root, string a, string b)
    {
        if (!IsGit(root)) return null;
        var (code, output) = Git(root, "merge-base", a, b);
        return code == 0 && output.Trim() is { Length: > 0 } sha ? sha : null;
    }

    /// <summary>Every file path in revision <paramref name="rev"/>'s tree under <paramref name="folder"/> (repo-relative,
    /// forward slashes; empty for the whole tree), read with <c>git ls-tree</c> without touching the working folder; null
    /// when the revision isn't there or there is no git. Blocking: call it off the UI thread.</summary>
    public static List<string>? FilesAt(string root, string rev, IGit git, string folder = "")
    {
        if (!IsGit(root)) return null;
        string[] args = folder.Length == 0
            ? ["ls-tree", "-r", "-z", "--full-tree", "--name-only", rev]
            : ["ls-tree", "-r", "-z", "--full-tree", "--name-only", rev, "--", folder.TrimEnd('/') + "/"];
        var (code, output) = Git(git, root, args);
        return code == 0 ? output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim('\n')).Where(p => p.Length > 0).ToList() : null;
    }

    /// <summary>A file as revision <paramref name="rev"/> has it (<c>git show rev:path</c>), or null when it hasn't.</summary>
    public static string? FileAt(string root, string rev, string path)
    {
        if (!IsGit(root)) return null;
        var (code, output) = Git(root, "show", $"{rev}:{path}");
        return code == 0 ? output : null;
    }

    /// <summary>Git tracks this file in the repo or worktree holding it (so a clone has it): false for an ignored or
    /// untracked file, one outside any repo, or no git here.</summary>
    public static bool Tracks(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (dir is null || !Directory.Exists(dir)) return false;
        return Git(dir, "ls-files", "--error-unmatch", "--", Path.GetFileName(file)).Code == 0;
    }

    /// <summary>The remote and remote ref (<c>refs/heads/main</c>) local branch <paramref name="branch"/> tracks, or null
    /// when it tracks none (or there is no such branch, or no git).</summary>
    public static (string Remote, string Ref)? UpstreamOf(string root, string branch)
    {
        if (!IsGit(root) || string.IsNullOrWhiteSpace(branch)) return null;
        var (code, output) = Git(root, "for-each-ref", "--format=%(upstream:remotename)%09%(upstream:remoteref)", $"refs/heads/{branch}");
        if (code != 0) return null;
        var parts = output.Trim().Split('\t');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].StartsWith("refs/heads/", StringComparison.Ordinal) ? (parts[0], parts[1]) : null;
    }

    /// <summary>Pushes local branch <paramref name="branch"/> to <paramref name="remoteRef"/> on <paramref name="remote"/>,
    /// never forced (no <c>--force</c>, no <c>+</c>), running the repo's own hooks, signed in as <paramref name="account"/>
    /// (<see cref="Talk"/>). The one call here that changes anything, and only on the remote.</summary>
    public static GitReply Push(string root, string remote, string branch, string remoteRef, string? account, TimeSpan wait, IHubCli hub) =>
        Talk(root, remote, account, wait, hub, "push", "--porcelain", remote, $"refs/heads/{branch}:{remoteRef}");

    /// <summary>A git call that talks to <paramref name="remote"/>: an HTTPS remote signs in with the project's account's
    /// token for this call only (an SSH one with its own key, as its URL's host alias picks). It never prompts, in the
    /// terminal or in a credential manager's window, and is ended (with whatever it started) after <paramref name="wait"/>.</summary>
    internal static GitReply Talk(string root, string remote, string? account, TimeSpan wait, IHubCli hub, params string[] args) =>
        TalkTo(root, Git(root, "remote", "get-url", remote).Output.Trim(), account, wait, args, GitRunner.Default.Git, hub);

    /// <summary><see cref="Talk"/> to a remote whose URL (<c>git remote get-url</c>) the caller already read, so a sync round
    /// that fetches and pushes asks for it once rather than three times (WOR-0360).</summary>
    internal static GitReply TalkVia(IGit git, IHubCli hub, string root, string url, string? account, TimeSpan wait, params string[] args) =>
        TalkTo(root, url, account, wait, args, git, hub);

    /// <summary>A git call in <paramref name="dir"/> that talks to <paramref name="url"/>, signed in as <see cref="Talk"/> is.
    /// The account's token is gh's for that account (<c>gh auth token --user</c>), so gh's active account is never switched.</summary>
    static GitReply TalkTo(string dir, string url, string? account, TimeSpan wait, string[] args, IGit git, IHubCli hub)
    {
        var env = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "never" };
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && GitHub.Token(account, hub) is { } token)
        {
            env["CARD_PUSH_TOKEN"] = token;
            args = ["-c", "credential.helper=", "-c", "credential.helper=!f() { echo username=x-access-token; echo \"password=$CARD_PUSH_TOKEN\"; }; f", .. args];
        }
        var r = GitRunner.Default.With(git).RunWith(dir, wait, env, null, args);
        return r.TimedOut ? new GitReply(-1, "", "git took too long", TimedOut: true) : new GitReply(r.Code, r.Output, r.Error);
    }

    /// <summary>Clones <paramref name="url"/> into <paramref name="target"/> (PRO-0008), signed in as
    /// <paramref name="account"/> the way <see cref="Talk"/> is, never prompting, ended after <paramref name="wait"/>.
    /// A target that is already there and not empty is refused before git runs. A clone that fails leaves nothing behind:
    /// a target folder that wasn't there before is deleted again (git does so itself, except when it is ended for taking
    /// too long). Blocking: call it off the UI thread. Null when it cloned, else what went wrong, in git's own words.</summary>
    public static string? Clone(string url, string target, string? account, TimeSpan wait, IHubCli hub)
    {
        if (string.IsNullOrWhiteSpace(url)) return "There is no remote to clone it from.";
        target = Path.GetFullPath(target).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(target);
        if (parent is null || !Directory.Exists(parent)) return $"{parent ?? target} isn't there.";
        var existed = Directory.Exists(target) || File.Exists(target);
        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
            return $"{target.Replace('\\', '/')} is already there, so nothing was cloned into it.";
        var r = TalkTo(parent, url, account, wait, ["clone", "--", url, target], GitRunner.Default.Git, hub);
        if (r.Code == 0 && IsGit(target)) return null;
        if (!existed) DeleteAll(target);
        // git's own reason, without its "Cloning into '…'..." line
        var said = string.Join(Environment.NewLine, (r.Error + "\n" + r.Output).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("Cloning into ", StringComparison.Ordinal)));
        return said.Length > 0 ? said : $"git clone ended with code {r.Code}.";
    }

    /// <summary>A folder deleted with all it holds, read-only files too (git makes its objects read-only); what is held is left.</summary>
    internal static void DeleteAll(string folder)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Every call through here only reads, so one git that never answered is run once more (WOR-0383).</summary>
    static (int Code, string Output) Git(string root, params string[] args) => Git(GitRunner.Default.Git, root, args);

    static (int Code, string Output) Git(IGit git, string root, params string[] args)
    {
        var r = GitRunner.Default.With(git).Read(root, TimeSpan.FromSeconds(30), args);
        return (r.Code, r.Output);
    }
}
