using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

/// <summary>The private settings repo that carries an instance's <c>synced/</c> folder between machines (PER-0008, plan
/// <c>docs/design/per-user-settings-sync.md</c>). <see cref="Connect"/> takes the account and the repo name (<see
/// cref="DefaultName"/>: <c>darg-settings-&lt;instance&gt;</c>, the plan's answer), reads the repo's visibility through gh as that
/// account (a public repo, or one whose visibility can't be read, is refused: the repo holds the ntfy token), clones it when
/// it exists or makes it private (<c>gh repo create --private</c>) when it doesn't, then merges this machine's <c>synced/</c>
/// files in: a file only here goes up, a file only in the repo comes down, and a file both have with different contents keeps
/// the repo's in place and this machine's beside it as a <c>.mine</c> copy, recorded in <c>sync/conflicts.json</c> through
/// <see cref="SyncConflicts"/> so the Sync panel lists it. <c>synced/</c> then is the clone itself, and what the merge changed
/// is committed (counts only) and pushed, never forced. The connection (account, repo) is kept per machine in
/// <c>settings-repo.json</c> in the instance folder, never in <c>synced/</c>. Every call runs git or gh: off the UI thread.</summary>
public static class SettingsRepo
{
    public const string FileName = "settings-repo.json";

    /// <summary>What this machine is connected to.</summary>
    public sealed record Connection(string Account, string Repo);

    /// <summary>How a <see cref="Connect"/> went: whether it did, what to say, and the files it kept both sides of.</summary>
    public sealed record Result(bool Connected, string Message, IReadOnlyList<SyncConflict> Conflicts);

    public static string FilePath(string? instanceFolder = null) => Path.Combine(instanceFolder ?? InstanceConfig.Folder(), FileName);

    /// <summary>The repo an instance's settings go to unless the person names another: <c>darg-settings-home</c> for home.</summary>
    public static string DefaultName(string? instanceFolder = null) =>
        "darg-settings-" + Path.GetFileName(Path.GetFullPath(instanceFolder ?? InstanceConfig.Folder()).TrimEnd('\\', '/'));

    public static Connection? Read(string? instanceFolder = null)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(FilePath(instanceFolder))) is JsonObject o
                && (string?)o["account"] is { Length: > 0 } account && (string?)o["repo"] is { Length: > 0 } repo)
                return new(account, repo);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }

    static void Write(string instance, Connection c) =>
        File.WriteAllText(FilePath(instance), new JsonObject { ["account"] = c.Account, ["repo"] = c.Repo }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>Connected: the connection is kept and <c>synced/</c> is a git clone of it.</summary>
    public static bool IsConnected(string? instanceFolder = null) =>
        Read(instanceFolder) is not null && Directory.Exists(Path.Combine(SyncedFolder.Path(instanceFolder), ".git"));

    static string UrlFor(string owner, string name) => $"https://github.com/{owner}/{name}.git";

    /// <summary>Connect <paramref name="instanceFolder"/> to <paramref name="account"/>'s <paramref name="repoName"/> (see the
    /// class). Nothing here is changed when it is refused; a failure after the repo is made leaves the repo and tells so.</summary>
    public static Result Connect(string? instanceFolder, string? account, string? repoName, IGit? git = null)
    {
        var before = Active.Value;
        Active.Value = GitRunner.On(git);
        try { return ConnectCore(instanceFolder, account, repoName); }
        finally { Active.Value = before; }
    }

    static Result ConnectCore(string? instanceFolder, string? account, string? repoName)
    {
        var instance = Path.GetFullPath(instanceFolder ?? InstanceConfig.Folder());
        account = account?.Trim();
        var name = repoName?.Trim() is { Length: > 0 } n ? n : DefaultName(instance);
        if (account is not { Length: > 0 }) return Refused("Pick the gh account the settings repo is under.");
        if (name.Contains('/') || name.Contains(' ')) return Refused($"\"{name}\" isn't a repo name: leave out the account and spaces.");
        if (IsConnected(instance))
            return Refused($"Already connected to {Read(instance)!.Account}/{Read(instance)!.Repo}.");
        if (Directory.Exists(Path.Combine(SyncedFolder.Path(instance), ".git")))
            return Refused("The synced folder is a git repo already, and this machine doesn't say which. Remove its .git folder to connect again.");
        if (GitHub.Token(account) is null) return Refused($"gh has no login for {account}.");

        var make = false;
        switch (GitHub.Visibility(account, name, account))
        {
            case RepoVisibility.Public:
                return Refused($"{account}/{name} is public. The settings repo holds the ntfy token, so Darg only connects a private one.");
            case RepoVisibility.Unknown:
                return Refused($"Darg couldn't read whether {account}/{name} is private as {account}, so it connected nothing.");
            case RepoVisibility.Missing:
                make = true;
                break;
        }
        if (make)
        {
            var (code, said) = GitHub.Run(null, GitHub.Token(account), "gh", "repo", "create", $"{account}/{name}", "--private",
                "--description", "Darg's settings, synced between machines");
            if (code != 0) return Refused($"Couldn't make the private {account}/{name}: {CardTravel.FirstLine(said)}");
            GitHub.Saw(account, name, account, RepoVisibility.Private);
        }

        var synced = SyncedFolder.Path(instance);
        Directory.CreateDirectory(synced);
        var temp = Path.Combine(instance, "synced.connecting");
        try
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);
            if (Git(temp, "init", "-q") is { Code: not 0 } init) return Refused($"git couldn't start a repo here: {Why("git init", init)}.");
            // files travel as they are: a checkout rewriting line endings would make every file differ from the other machine's
            Git(temp, "config", "core.autocrlf", "false");
            if (Git(temp, "remote", "add", "origin", UrlFor(account, name)) is { Code: not 0 } added) return Refused($"git couldn't add the remote: {Why("git remote add", added)}.");

            string branch = "main";
            if (!make)
            {
                var fetch = GitAs(temp, "origin", account, "fetch", "-q", "origin");
                if (fetch.Code != 0) return Refused($"Couldn't clone {account}/{name}: {Why("git fetch", fetch)}");
                var remote = Git(temp, "for-each-ref", "--format=%(refname:strip=3)", "refs/remotes/origin").Output
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(b => b != "HEAD").ToList();
                if (remote.Count > 0)
                {
                    branch = remote.Contains("main") ? "main" : remote.Contains("master") ? "master" : remote[0];
                    var checkout = Git(temp, "checkout", "-q", "-B", branch, $"origin/{branch}");
                    if (checkout.Code != 0) return Refused($"Couldn't check out {account}/{name}: {Why("git checkout", checkout)}");
                }
            }
            if (Git(temp, "symbolic-ref", "--short", "HEAD").Output.Trim() != branch)
                Git(temp, "symbolic-ref", "HEAD", $"refs/heads/{branch}");

            // their side: what the repo has; mine: what is in synced/ now
            var machine = Machines.This(instance);
            var conflicts = new List<SyncConflict>();
            int came = 0;
            foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Where(f => !InGit(temp, f)))
            {
                var rel = Path.GetRelativePath(temp, file).Replace('\\', '/');
                var here = Path.Combine(synced, rel);
                var theirs = File.ReadAllBytes(file);
                if (!File.Exists(here))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(here)!);
                    File.WriteAllBytes(here, theirs);
                    came++;
                }
                else if (SyncConflicts.Keep(synced, new SyncSides(rel, new(File.ReadAllBytes(here), machine), new(theirs, null))) is { } row)
                    conflicts.Add(row);
            }

            // synced/ becomes the clone: the repo's own folder moves in, and its working copy is what synced/ now holds
            Directory.Move(Path.Combine(temp, ".git"), Path.Combine(synced, ".git"));
            Write(instance, new Connection(account, name));
            var tail = Finish(synced, account, machine, branch, came, conflicts.Count);
            var said = $"Connected {account}/{name}" + (make ? " (made, private)" : "") + ". " + tail.Text;
            return new Result(tail.Pushed, tail.Pushed ? said : said + " Not pushed yet.", conflicts);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static Result Refused(string why) => new(false, why, []);

    // ----- git that dies before it runs (WOR-0394, as WOR-0338 did for sync rounds) -----

    /// <summary>The git of the <see cref="Connect"/> running in this async flow, set by it alone.</summary>
    static readonly AsyncLocal<GitClient?> Active = new();

    /// <summary>A git that never ran: an exit code outside 0 to 255 and nothing said, as Windows' 0xC0000142 on a machine
    /// short of memory. A timeout says so, so it isn't one.</summary>
    internal static bool Died((int Code, string Output) r) => (r.Code < 0 || r.Code > 255) && r.Output.Trim().Length == 0;

    /// <summary>git in <paramref name="folder"/>, run once more <see cref="SyncRound.DiedRetry"/> later when the first
    /// <see cref="Died"/>: one that never started changed nothing, so every step here can be run again. Given
    /// <see cref="SyncRound.GitWait"/>, as a round's git is: at 96% committed a <c>git commit</c> here outran CardTravel's 30 s.</summary>
    static (int Code, string Output) Git(string folder, params string[] args) =>
        Twice(args, () => CardTravel.Git(Active.Value ?? GitRunner.On(null), folder, SyncRound.GitWait, args));

    /// <summary><see cref="Git"/> talking to the remote as <paramref name="account"/>.</summary>
    static (int Code, string Output) GitAs(string folder, string remote, string account, params string[] args) =>
        Twice(args, () => CardTravel.GitAs(folder, remote, account, args));

    static (int Code, string Output) Twice(string[] args, Func<(int Code, string Output)> run)
    {
        (int Code, string Output) Once() => run();
        var r = Once();
        if (!Died(r)) return r;
        Thread.Sleep(SyncRound.DiedRetry);
        return Once();
    }

    /// <summary>Why <paramref name="step"/> failed: its exit code (<see cref="SyncRound.ExitText"/>) and git's first line, or
    /// that it said nothing, so a failure always names the step and code.</summary>
    internal static string Why(string step, (int Code, string Output) r) => r.Output.Trim().Length > 0
        ? $"{step} exited {SyncRound.ExitText(r.Code)}: {CardTravel.FirstLine(r.Output)}"
        : $"{step} exited {SyncRound.ExitText(r.Code)} and said nothing";

    static bool InGit(string root, string file) =>
        Path.GetRelativePath(root, file).Split('\\', '/').FirstOrDefault() == ".git";

    /// <summary>Commit what the merge changed (counts only: no file or setting names go into a commit) and push the branch.</summary>
    static (bool Pushed, string Text) Finish(string synced, string account, MachineMark machine, string branch, int came, int kept)
    {
        string[] who = Git(synced, "config", "user.email").Output.Trim().Length > 0 ? [] : ["-c", "user.name=Darg", "-c", "user.email=darg@localhost"];
        Git(synced, "add", "-A");
        var staged = Git(synced, "diff", "--cached", "--name-only", "-z").Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Length;
        if (staged > 0)
        {
            var message = $"Darg settings: connected, {staged} file{(staged == 1 ? "" : "s")}";
            if (SyncRound.Refuses(message) is { } refused) return (false, $"Couldn't commit: {refused}.");
            var commit = Git(synced, [.. who, "commit", "-q", "-m", message, "-m", SyncRound.Trailer(machine)]);
            if (commit.Code != 0) return (false, $"Couldn't commit: {Why("git commit", commit)}.");
        }
        var ahead = Git(synced, "rev-list", "--count", $"origin/{branch}..HEAD");
        if (ahead.Code == 0 && ahead.Output.Trim() == "0")
            return (true, Summary(came, kept, "nothing to push."));
        var push = GitAs(synced, "origin", account, "push", "--porcelain", "-u", "origin", $"HEAD:refs/heads/{branch}");
        return push.Code == 0
            ? (true, Summary(came, kept, "pushed."))
            : (false, $"{Summary(came, kept, "")}Couldn't push: {Why("git push", push)}.");
    }

    static string Summary(int came, int kept, string end)
    {
        var parts = new List<string>();
        if (came > 0) parts.Add($"{came} file{(came == 1 ? "" : "s")} came from the repo");
        if (kept > 0) parts.Add($"{kept} differed and {(kept == 1 ? "is" : "are")} in the Sync panel");
        return (parts.Count == 0 ? "" : string.Join("; ", parts) + (end.Length > 0 ? "; " : ". ")) + end;
    }
}
