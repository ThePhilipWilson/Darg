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
    /// makes one.</param>
    public TwoMachines(string? dir = null, string? pcRepo = null)
    {
        _ownDir = dir is null;
        _dir = dir ?? Directory.CreateTempSubdirectory("darg-sync-").FullName;
        Directory.CreateDirectory(_dir);
        Remote = Path.Combine(_dir, "remote.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", Remote);

        var pc = pcRepo ?? Path.Combine(_dir, "pc", "repo");
        if (pcRepo is null)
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
        Pc = new Side(pc, new MachineMark("pc-machine", "PC", "windows"));
        AttachPc();

        var mac = Path.Combine(_dir, "mac", "repo");
        Git(_dir, "clone", "-q", "-b", "main", Remote, mac);
        Configure(mac);
        Mac = new Side(mac, new MachineMark("mac-machine", "the Mac", "mac"));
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

    static void Configure(string repo)
    {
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
        if (!_ownDir) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
