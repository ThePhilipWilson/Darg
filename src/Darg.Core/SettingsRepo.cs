using System.Text.Json;
using System.Text.Json.Nodes;
using Darg.Core.Sync.Adapters;

namespace Darg.Core.Sync;

public sealed class SettingsRepo
{
    public const string FileName = "settings-repo.json";

    public sealed record Connection(string Account, string Repo);

    public sealed record Result(bool Connected, string Message, IReadOnlyList<SyncConflict> Conflicts);

    public static string FilePath(string instanceFolder) => Path.Combine(instanceFolder, FileName);

    public static string DefaultName(string instanceFolder) =>
        "darg-settings-" + Path.GetFileName(Path.GetFullPath(instanceFolder).TrimEnd('\\', '/'));

    public static Connection? Read(string instanceFolder, IFileStore? files = null)
    {
        try
        {
            if (JsonNode.Parse((files ?? SyncLockSeams.Files).ReadAllText(FilePath(instanceFolder))) is JsonObject o
                && (string?)o["account"] is { Length: > 0 } account && (string?)o["repo"] is { Length: > 0 } repo)
                return new(account, repo);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }

    static void Write(IFileStore files, string instance, Connection c) =>
        files.WriteAllText(FilePath(instance), new JsonObject { ["account"] = c.Account, ["repo"] = c.Repo }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    public static bool IsConnected(string instanceFolder, IFileStore? files = null) =>
        Read(instanceFolder, files) is not null && (files ?? SyncLockSeams.Files).DirectoryExists(Path.Combine(SyncedFolder.Path(instanceFolder), ".git"));

    static string UrlFor(string owner, string name) => $"https://github.com/{owner}/{name}.git";

    public static Result Connect(string instanceFolder, string? account, string? repoName, IGit git, IHubCli hub, MachineMark machine, IFileStore? files = null) =>
        new SettingsRepo(GitRunner.Default.With(git), hub, files ?? SyncLockSeams.Files).ConnectCore(instanceFolder, account, repoName, machine);

    readonly GitClient _git;
    readonly IHubCli _hub;

    readonly IFileStore _files;

    SettingsRepo(GitClient git, IHubCli hub, IFileStore files) { _git = git; _hub = hub; _files = files; }

    Result ConnectCore(string instanceFolder, string? account, string? repoName, MachineMark machine)
    {
        var instance = Path.GetFullPath(instanceFolder);
        account = account?.Trim();
        var name = repoName?.Trim() is { Length: > 0 } n ? n : DefaultName(instance);
        if (account is not { Length: > 0 }) return Refused("Pick the gh account the settings repo is under.");
        if (name.Contains('/') || name.Contains(' ')) return Refused($"\"{name}\" isn't a repo name: leave out the account and spaces.");
        if (IsConnected(instance, _files))
            return Refused($"Already connected to {Read(instance, _files)!.Account}/{Read(instance, _files)!.Repo}.");
        if (_files.DirectoryExists(Path.Combine(SyncedFolder.Path(instance), ".git")))
            return Refused("The synced folder is a git repo already, and this machine doesn't say which. Remove its .git folder to connect again.");
        if (GitHub.Token(account, _hub) is null) return Refused($"gh has no login for {account}.");

        var make = false;
        switch (GitHub.Visibility(account, name, account, _hub))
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
            var (code, said) = GitHub.Run(_hub, null, GitHub.Token(account, _hub), "gh", "repo", "create", $"{account}/{name}", "--private",
                "--description", "Darg's settings, synced between machines");
            if (code != 0) return Refused($"Couldn't make the private {account}/{name}: {CardTravel.FirstLine(said)}");
            GitHub.Saw(account, name, account, RepoVisibility.Private);
        }

        var synced = SyncedFolder.Path(instance);
        _files.CreateDirectory(synced);
        var temp = Path.Combine(instance, "synced.connecting");
        try
        {
            if (_files.DirectoryExists(temp)) _files.DeleteTree(temp);
            _files.CreateDirectory(temp);
            if (Git(temp, "init", "-q") is { Code: not 0 } init) return Refused($"git couldn't start a repo here: {Why("git init", init)}.");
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

                    var conflicts = new List<SyncConflict>();
            int came = 0;
            foreach (var file in _files.Files(temp, "*", recursive: true).Where(f => !InGit(temp, f)))
            {
                var rel = Path.GetRelativePath(temp, file).Replace('\\', '/');
                var here = Path.Combine(synced, rel);
                var theirs = _files.ReadAllBytes(file);
                if (!_files.Exists(here))
                {
                    _files.CreateDirectory(Path.GetDirectoryName(here)!);
                    _files.WriteAllBytes(here, theirs);
                    came++;
                }
                else if (SyncConflicts.Keep(synced, new SyncSides(rel, new(_files.ReadAllBytes(here), machine), new(theirs, null)), store: _files) is { } row)
                    conflicts.Add(row);
            }

            _files.MoveFolder(Path.Combine(temp, ".git"), Path.Combine(synced, ".git"));
            Write(_files, instance, new Connection(account, name));
            var tail = Finish(synced, account, machine, branch, came, conflicts.Count);
            var said = $"Connected {account}/{name}" + (make ? " (made, private)" : "") + ". " + tail.Text;
            return new Result(tail.Pushed, tail.Pushed ? said : said + " Not pushed yet.", conflicts);
        }
        finally
        {
            try { if (_files.DirectoryExists(temp)) _files.DeleteTree(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static Result Refused(string why) => new(false, why, []);


    internal static bool Died((int Code, string Output) r) => (r.Code < 0 || r.Code > 255) && r.Output.Trim().Length == 0;

    (int Code, string Output) Git(string folder, params string[] args) =>
        Twice(() => CardTravel.Git(_git, folder, SyncRound.GitWait, args));

    (int Code, string Output) GitAs(string folder, string remote, string account, params string[] args) =>
        Twice(() => CardTravel.GitAs(folder, remote, account, _hub, args));

    static (int Code, string Output) Twice(Func<(int Code, string Output)> run)
    {
        (int Code, string Output) Once() => run();
        var r = Once();
        if (!Died(r)) return r;
        Thread.Sleep(SyncRound.DiedRetry);
        return Once();
    }

    internal static string Why(string step, (int Code, string Output) r) => r.Output.Trim().Length > 0
        ? $"{step} exited {SyncRound.ExitText(r.Code)}: {CardTravel.FirstLine(r.Output)}"
        : $"{step} exited {SyncRound.ExitText(r.Code)} and said nothing";

    static bool InGit(string root, string file) =>
        Path.GetRelativePath(root, file).Split('\\', '/').FirstOrDefault() == ".git";

    (bool Pushed, string Text) Finish(string synced, string account, MachineMark machine, string branch, int came, int kept)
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
