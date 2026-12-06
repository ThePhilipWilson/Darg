using System.Diagnostics;
using System.Text;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>Two machines syncing one project's <c>.darg</c> through a bare remote, for the sync tests (AUT-0003 and the
/// auto-sync cards after it): <see cref="Pc"/> is this machine (a repo of its own, or a test's existing one, such as the
/// integration tests' app's), <see cref="Mac"/> a second clone that plays the other machine. Each one's <c>.darg</c> is a
/// worktree on the orphan <c>darg</c> branch, as the .darg-on-its-own-branch feature makes it, and both are already in
/// step when made. Shared by the unit and integration tests.</summary>
public sealed class TwoMachines : IDisposable
{
    public const string Branch = "darg";
    const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    readonly string _dir;
    readonly bool _ownDir;

    /// <summary>The bare remote both push to.</summary>
    public string Remote { get; }
    public Side Pc { get; }
    public Side Mac { get; }

    /// <param name="dir">A folder for the remote and the Mac's clone (and the PC's repo when <paramref name="pcRepo"/> is null);
    /// a temp folder deleted on Dispose when null.</param>
    /// <param name="pcRepo">An existing repo to be the PC (its plain <c>.darg</c>, if any, is moved onto the branch); null
    /// makes one, as a copy of <see cref="Template"/>.</param>
    public TwoMachines(string? dir = null, string? pcRepo = null) : this(dir, pcRepo, copy: pcRepo is null) { }

    TwoMachines(string? dir, string? pcRepo, bool copy)
    {
        _ownDir = dir is null;
        _dir = dir ?? Directory.CreateTempSubdirectory("darg-sync-").FullName;
        Directory.CreateDirectory(_dir);
        Remote = Path.Combine(_dir, "remote.git");
        Pc = new Side(pcRepo ?? Path.Combine(_dir, "pc", "repo"), new MachineMark("pc-machine", "PC", "windows"));
        Mac = new Side(Path.Combine(_dir, "mac", "repo"), new MachineMark("mac-machine", "the Mac", "mac"));
        if (copy) CopyFrom(Template.Value, _dir);
        else Build(pcRepo is null);
    }

    /// <summary>A PC repo of its own, the remote and the Mac, made with git once per test process (WOR-0356): about 20 git
    /// calls, two pushes and a clone, which was half a sync test's time and far more on a machine loaded with other
    /// suites. Each <c>new TwoMachines()</c> copies it and rewrites the absolute paths git keeps (the remotes' URLs, the
    /// worktrees' <c>gitdir</c> files), so it starts no git at all. Deleted as the process exits.</summary>
    public static readonly Lazy<string> Template = new(() =>
    {
        var dir = Directory.CreateTempSubdirectory("darg-sync-template-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => DeleteTree(dir);
        _ = new TwoMachines(dir, null, copy: false);
        return dir;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The template's files into <paramref name="to"/>, every text file outside <c>objects</c> naming the
    /// template's folder (in any spelling git writes: backslashes, forward slashes, a config's doubled backslashes) made
    /// to name <paramref name="to"/> instead.</summary>
    public static void CopyFrom(string template, string to)
    {
        var slash = template.Replace('\\', '/');
        var doubled = template.Replace("\\", "\\\\");
        var spellings = new List<(string From, string To)> { (doubled, to.Replace("\\", "\\\\")), (template, to), (slash, to.Replace('\\', '/')) }
            .DistinctBy(s => s.From).ToList();
        foreach (var dir in Directory.EnumerateDirectories(template, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(template, dir)));
        foreach (var file in Directory.EnumerateFiles(template, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(template, file);
            var dest = Path.Combine(to, rel);
            if (rel.Split(Path.DirectorySeparatorChar).Contains("objects") || new FileInfo(file).Length > 64 * 1024) { File.Copy(file, dest); continue; }
            var bytes = File.ReadAllBytes(file);
            var text = Array.IndexOf(bytes, (byte)0) >= 0 ? null : Encoding.UTF8.GetString(bytes);
            var changed = text;
            if (changed is not null) foreach (var (from, into) in spellings) changed = changed.Replace(from, into, StringComparison.OrdinalIgnoreCase);
            if (changed == text) File.WriteAllBytes(dest, bytes);
            else File.WriteAllText(dest, changed, new UTF8Encoding(false));
        }
    }

    void Build(bool newPc)
    {
        Git(_dir, "init", "-q", "--bare", "-b", "main", Remote);
        var pc = Pc.Repo;
        if (newPc)
        {
            Directory.CreateDirectory(pc);
            Git(pc, "init", "-q", "-b", "main");
            Configure(pc);
            File.WriteAllText(Path.Combine(pc, "README.md"), "# Proj\n");
            Git(pc, "add", "README.md");
            Git(pc, "commit", "-q", "-m", "code");
        }
        else Configure(pc);
        Git(pc, "remote", "add", "origin", Remote);
        Git(pc, "push", "-q", "origin", "HEAD:refs/heads/main");
        AttachPc();

        var mac = Mac.Repo;
        Git(_dir, "clone", "-q", "-b", "main", Remote, mac);
        Configure(mac);
        ProjectData.Exclude(mac);
        Git(mac, "worktree", "add", "-q", Mac.Darg, Branch);
    }

    /// <summary>The PC's <c>.darg</c> onto an orphan <c>darg</c> branch in a worktree, with whatever was in the plain folder
    /// brought in, committed and pushed.</summary>
    void AttachPc()
    {
        ProjectData.Exclude(Pc.Repo);
        var aside = Pc.Darg + ".before-sync";
        if (Directory.Exists(Pc.Darg)) Directory.Move(Pc.Darg, aside);
        var root = Git(Pc.Repo, "commit-tree", EmptyTree, "-m", "Darg: a branch of its own").Trim();
        Git(Pc.Repo, "branch", Branch, root);
        Git(Pc.Repo, "worktree", "add", "-q", Pc.Darg, Branch);
        if (Directory.Exists(aside))
        {
            foreach (var f in Directory.EnumerateFiles(aside, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(Pc.Darg, Path.GetRelativePath(aside, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(f, to);
            }
            Directory.Delete(aside, true);
        }
        if (Pc.Read("tasks/Main/board.json") is null) Pc.Write("tasks/Main/board.json", "{ \"prefix\": \"SYN\" }\n"); // a board brought in stays as it was
        Git(Pc.Darg, "add", "-A");
        Git(Pc.Darg, "commit", "-q", "-m", "Darg: brought in this machine's .darg", "-m", SyncRound.Trailer(Pc.Mark));
        Git(Pc.Darg, "push", "-q", "origin", $"{Branch}:{Branch}");
    }

    /// <summary>The settings every machine's repo gets. Written into its config file when it has one of its own (four git
    /// processes a repo were ~0.4 s idle and seconds on a loaded machine, in every sync integration test, WOR-0360);
    /// through git otherwise.</summary>
    static void Configure(string repo)
    {
        var config = Path.Combine(repo, ".git", "config");
        if (File.Exists(config))
        {
            File.AppendAllText(config, "[user]\n\tname = Darg tests\n\temail = tests@example.com\n[core]\n\tautocrlf = false\n[commit]\n\tgpgsign = false\n");
            return;
        }
        Git(repo, "config", "user.name", "Darg tests");
        Git(repo, "config", "user.email", "tests@example.com");
        Git(repo, "config", "core.autocrlf", "false");
        Git(repo, "config", "commit.gpgsign", "false");
    }

    /// <summary>The branch as the remote has it: <c>git show darg:&lt;path&gt;</c>, null when it has no such file.</summary>
    public string? OnRemote(string path)
    {
        var (code, output) = TryGit(Remote, "show", $"{Branch}:{path}");
        return code == 0 ? output : null;
    }

    /// <summary>One machine: its code repo, its <c>.darg</c> worktree, and how it names itself in commits.</summary>
    public sealed class Side(string repo, MachineMark mark)
    {
        public string Repo { get; } = repo;
        public string Darg { get; } = Path.Combine(repo, ProjectData.FolderName);
        public MachineMark Mark { get; } = mark;

        public string PathOf(string relative) => Path.Combine(Darg, relative.Replace('/', Path.DirectorySeparatorChar));

        public void Write(string relative, string text)
        {
            var file = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        public string? Read(string relative) => File.Exists(PathOf(relative)) ? File.ReadAllText(PathOf(relative)) : null;

        public void Delete(string relative) => File.Delete(PathOf(relative));

        /// <summary>A card file's path on a board: <c>tasks/&lt;board&gt;/items/&lt;id&gt; - &lt;title&gt;.md</c>.</summary>
        public static string Card(string id, string title, string board = "Main") => $"tasks/{board}/items/{id} - {title}.md";

        /// <summary>A round as Darg runs it on this machine, against origin. Its fetch and push to the bare remote get two
        /// minutes: on a machine loaded with other suites a local git call ran past 20 s and the round read as Offline
        /// (WOR-0338). A remote that is gone (<see cref="Offline"/>) still fails at once.</summary>
        public SyncResult Round(Func<SyncRequest, SyncRequest>? with = null)
        {
            var r = new SyncRequest(Darg, Branch, "origin", Mark) { NetworkWait = TimeSpan.FromMinutes(2), LockWait = TimeSpan.FromSeconds(60) };
            return SyncRound.Run(with is null ? r : with(r));
        }

        /// <summary>Plain git in this machine's <c>.darg</c>.</summary>
        public string Git(params string[] args) => TwoMachines.Git(Darg, args);

        /// <summary>The newest commit's whole message.</summary>
        public string LastMessage() => Git("log", "-1", "--format=%B").Trim();

        /// <summary>The remote stops answering (its URL points nowhere), until <see cref="Online"/>.</summary>
        public void Offline() => TwoMachines.Git(Repo, "remote", "set-url", "origin", Path.Combine(Path.GetDirectoryName(Repo)!, "gone", "remote.git"));

        public void Online(string remote) => TwoMachines.Git(Repo, "remote", "set-url", "origin", remote);
    }

    public static string Git(string cwd, params string[] args)
    {
        var (code, output) = TryGit(cwd, args);
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} in {cwd}: {output}");
        return output;
    }

    public static (int Code, string Output) TryGit(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, p.ExitCode == 0 ? output.Result : error.Result + output.Result);
    }

    public void Dispose()
    {
        if (_ownDir) DeleteTree(_dir);
    }

    static void DeleteTree(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
