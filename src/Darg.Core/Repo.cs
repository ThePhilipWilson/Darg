using System.Globalization;
using System.Text;

namespace Darg.Core.Git;

public sealed record RepoStatus(string Branch, int Ahead, int Behind, IReadOnlyDictionary<string, string> Changed, string? Upstream = null)
{
    public static readonly RepoStatus None = new("", 0, 0, new Dictionary<string, string>());

    public bool Detached => Branch.StartsWith("HEAD (no branch)", StringComparison.Ordinal);
}

public sealed record Commit(string Hash, string Subject, string Author, DateTimeOffset When);

public sealed record GitReply(int Code, string Output, string Error, bool TimedOut = false);

public static class Repo
{
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "bin", "obj", "node_modules", "Library", "Temp", "Logs", ".vs", ".idea", "__pycache__" };

    public static bool IsGit(string root) => GitRunner.Default.Git.IsRepo(root);

    static IFileStore Disk(IFileStore? files) => files ?? Adapters.RepoSeams.Files;

    public static List<string> Files(string root, int max = 200_000, IFileStore? store = null)
    {
        var files = Disk(store);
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
                foreach (var d in files.Folders(dir))
                    if (!Skip.Contains(Path.GetFileName(d))) stack.Push(d);
                list.AddRange(files.Files(dir).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')));
            }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    public static RepoStatus Status(string root, IGit git, TimeProvider? clock = null)
    {
        if (!IsGit(root)) return RepoStatus.None;
        var (code, output) = Git(git, clock, root, "status", "--porcelain=v1", "-b", "-z", "--untracked-files=all");
        return code == 0 ? ParseStatus(output) : RepoStatus.None;
    }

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
            if (xy[0] is 'R' or 'C') i++;
        }
        return new RepoStatus(branch, ahead, behind, changed, upstream);
    }

    public static List<Commit> Log(string root, IGit git, int count = 5, TimeProvider? clock = null)
    {
        if (!IsGit(root)) return [];
        var (code, output) = Git(git, clock, root, "log", $"-n{count}", "--format=%h%x1f%s%x1f%an%x1f%cI%x1e");
        return code == 0 ? ParseLog(output) : [];
    }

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

    public static (string? Text, string Why) Read(string path, long maxBytes = 2_000_000, IFileStore? store = null)
    {
        var files = Disk(store);
        if (!files.Exists(path)) return (null, "The file isn't there any more.");
        var length = files.Stamp(path).Length;
        if (length > maxBytes) return (null, $"{length / 1024:N0} KB is too big to show here.");
        var bytes = files.ReadAllBytes(path);
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0)) return (null, "A binary file.");
        return (Encoding.UTF8.GetString(bytes).TrimStart('﻿'), "");
    }

    public static List<string> Remotes(string root)
    {
        if (!IsGit(root)) return [];
        var (code, output) = Git(root, "remote");
        return code == 0 ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : [];
    }

    public static int? Unpushed(string root, string branch, IGit git)
    {
        if (!IsGit(root) || string.IsNullOrWhiteSpace(branch)) return null;
        var (code, output) = Git(git, root, "rev-list", "--count", $"refs/heads/{branch}", "--not", "--remotes");
        return code == 0 && int.TryParse(output.Trim(), out var n) ? n : null;
    }

    public static string? MergeBase(string root, string a, string b)
    {
        if (!IsGit(root)) return null;
        var (code, output) = Git(root, "merge-base", a, b);
        return code == 0 && output.Trim() is { Length: > 0 } sha ? sha : null;
    }

    public static List<string>? FilesAt(string root, string rev, IGit git, string folder = "")
    {
        if (!IsGit(root)) return null;
        string[] args = folder.Length == 0
            ? ["ls-tree", "-r", "-z", "--full-tree", "--name-only", rev]
            : ["ls-tree", "-r", "-z", "--full-tree", "--name-only", rev, "--", folder.TrimEnd('/') + "/"];
        var (code, output) = Git(git, root, args);
        return code == 0 ? output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim('\n')).Where(p => p.Length > 0).ToList() : null;
    }

    public static string? FileAt(string root, string rev, string path)
    {
        if (!IsGit(root)) return null;
        var (code, output) = Git(root, "show", $"{rev}:{path}");
        return code == 0 ? output : null;
    }

    public static bool Tracks(string file, IFileStore? store = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (dir is null || !Disk(store).DirectoryExists(dir)) return false;
        return Git(dir, "ls-files", "--error-unmatch", "--", Path.GetFileName(file)).Code == 0;
    }

    public static (string Remote, string Ref)? UpstreamOf(string root, string branch)
    {
        if (!IsGit(root) || string.IsNullOrWhiteSpace(branch)) return null;
        var (code, output) = Git(root, "for-each-ref", "--format=%(upstream:remotename)%09%(upstream:remoteref)", $"refs/heads/{branch}");
        if (code != 0) return null;
        var parts = output.Trim().Split('\t');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].StartsWith("refs/heads/", StringComparison.Ordinal) ? (parts[0], parts[1]) : null;
    }

    public static GitReply Push(string root, string remote, string branch, string remoteRef, string? account, TimeSpan wait, IHubCli hub) =>
        Push(root, remote, branch, remoteRef, account, wait, hub, GitRunner.Default.Git);

    public static GitReply Push(string root, string remote, string branch, string remoteRef, string? account, TimeSpan wait, IHubCli hub, IGit git) =>
        Talk(git, root, remote, account, wait, hub, "push", "--porcelain", remote, $"refs/heads/{branch}:{remoteRef}");

    internal static GitReply Talk(string root, string remote, string? account, TimeSpan wait, IHubCli hub, params string[] args) =>
        Talk(GitRunner.Default.Git, root, remote, account, wait, hub, args);

    internal static GitReply Talk(IGit git, string root, string remote, string? account, TimeSpan wait, IHubCli hub, params string[] args) =>
        TalkTo(root, Git(git, root, "remote", "get-url", remote).Output.Trim(), account, wait, args, git, hub);

    internal static GitReply TalkVia(IGit git, IHubCli hub, string root, string url, string? account, TimeSpan wait, params string[] args) =>
        TalkTo(root, url, account, wait, args, git, hub);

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

    public static string? Clone(string url, string target, string? account, TimeSpan wait, IHubCli hub, IFileStore? store = null)
    {
        var files = Disk(store);
        if (string.IsNullOrWhiteSpace(url)) return "There is no remote to clone it from.";
        target = Path.GetFullPath(target).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(target);
        if (parent is null || !files.DirectoryExists(parent)) return $"{parent ?? target} isn't there.";
        var existed = files.DirectoryExists(target) || files.Exists(target);
        if (files.Exists(target) || (files.DirectoryExists(target) && !files.IsEmpty(target)))
            return $"{target.Replace('\\', '/')} is already there, so nothing was cloned into it.";
        var r = TalkTo(parent, url, account, wait, ["clone", "--", url, target], GitRunner.Default.Git, hub);
        if (r.Code == 0 && IsGit(target)) return null;
        if (!existed) DeleteAll(target, files);
        var said = string.Join(Environment.NewLine, (r.Error + "\n" + r.Output).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("Cloning into ", StringComparison.Ordinal)));
        return said.Length > 0 ? said : $"git clone ended with code {r.Code}.";
    }

    internal static void DeleteAll(string folder, IFileStore? store = null) => Disk(store).ForceDeleteTree(folder);

    static (int Code, string Output) Git(string root, params string[] args) => Git(GitRunner.Default.Git, null, root, args);

    static (int Code, string Output) Git(IGit git, string root, params string[] args) => Git(git, null, root, args);

    static (int Code, string Output) Git(IGit git, TimeProvider? clock, string root, params string[] args)
    {
        var r = new GitClient(git, clock).Read(root, TimeSpan.FromSeconds(30), args);
        return (r.Code, r.Output);
    }
}
