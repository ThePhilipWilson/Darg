using System.Diagnostics;
using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>DAR-0003: where a repo's darg branch is pushed. gh is tools/perf/fake_gh.py with a file of the repos GitHub
/// has (FAKE_GH_REPOS); origin is a GitHub URL that git's insteadOf points at a bare repo in the test's folder, as is
/// the private -darg repo's, so pushes land somewhere a test can look.</summary>
public sealed class DargRemoteTests : IDisposable
{
    const string Owner = "example-studio";
    readonly string _dir = Directory.CreateTempSubdirectory("darg-remote-").FullName;
    // a name of its own per test: visibility reads are kept by owner/name for 10 minutes across the process
    readonly string _name = "Proj" + Guid.NewGuid().ToString("N")[..8];
    readonly string _account = "acct-" + Guid.NewGuid().ToString("N")[..8];
    readonly string _repo, _origin, _dargBare, _repos, _log, _gh;
    readonly GhSim _sim = new();
    IHubCli _cli;
    bool _process; // the one end-to-end case, through tools/perf/fake_gh.py

    public DargRemoteTests()
    {
        _origin = Path.Combine(_dir, "origin.git");
        _dargBare = Path.Combine(_dir, "origin-darg.git");
        Git(_dir, "init", "-q", "--bare", "-b", "main", _origin);
        Git(_dir, "init", "-q", "--bare", "-b", "main", _dargBare);
        _repo = Path.Combine(_dir, "Repo");
        Git(_dir, "init", "-q", "-b", "main", _repo);
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "code");
        Git(_repo, "add", "."); Git(_repo, "commit", "-q", "-m", "code");
        // the darg branch, as DargBranch makes it: no code history
        var root = Git(_repo, "commit-tree", "4b825dc642cb6eb9a060e54bf8d69288fbee4904", "-m", "Darg").Trim();
        Git(_repo, "branch", DargRemote.Branch, root);
        _repos = Path.Combine(_dir, "repos.json");
        _log = Path.Combine(_dir, "gh.jsonl");
        _gh = MakeGh(_dir);
        _cli = new FakeHubCli(_sim.Run);
    }

    string Origin(bool ssh) => ssh ? $"git@github.com-thephilipwilson:{Owner}/{_name}.git" : $"https://github.com/{Owner}/{_name}.git";

    /// <summary>origin at the GitHub URL, with git sent to the bare repos for it and for the -darg URL made from it.</summary>
    void SetOrigin(string url)
    {
        Git(_repo, "remote", "add", "origin", url);
        Git(_repo, "config", $"url.{_origin.Replace('\\', '/')}.insteadOf", url);
        Git(_repo, "config", $"url.{_dargBare.Replace('\\', '/')}.insteadOf", DargRemote.UrlFor(url)!);
    }

    void GitHubHas(params (string Name, string Visibility)[] repos)
    {
        var o = new JsonObject();
        _sim.Repos.Clear();
        foreach (var (n, v) in repos) { o[$"{Owner}/{n}"] = new JsonObject { ["visibility"] = v }; _sim.Repos[$"{Owner}/{n}"] = (v, ""); }
        File.WriteAllText(_repos, o.ToJsonString());
    }

    /// <summary>The repos GitHub has now, as {name: {visibility, token}}.</summary>
    JsonObject GitHubNow()
    {
        if (_process) return JsonNode.Parse(File.ReadAllText(_repos))!.AsObject();
        var o = new JsonObject();
        foreach (var (n, r) in _sim.Repos) o[n] = new JsonObject { ["visibility"] = r.Visibility, ["token"] = r.Token };
        return o;
    }

    IDisposable Gh(bool noLogin = false, int dies = 0, int tokenDies = 0)
    {
        _sim.NoLogin = noLogin;
        _sim.Dies = dies;
        _sim.TokenDies = tokenDies;
        return new NoOp();
    }

    /// <summary>The end-to-end case: the real adapter running tools/perf/fake_gh.py.</summary>
    void GhThroughProcess()
    {
        _process = true;
        _cli = new ProcessHubCli(_gh, new Dictionary<string, string> { ["FAKE_GH_REPOS"] = _repos, ["FAKE_GH_LOG"] = _log });
    }

    sealed class NoOp : IDisposable { public void Dispose() { } }

    List<string> GhCalls() => _process ? (File.Exists(_log) ? File.ReadAllLines(_log).ToList() : []) : _sim.Log.ToList();

    /// <summary>gh as GitHub answers it, with no process: what tools/perf/fake_gh.py does for auth token, repo view and repo
    /// create. Anything but gh (git) runs for real.</summary>
    sealed class GhSim
    {
        public readonly Dictionary<string, (string Visibility, string Token)> Repos = new(StringComparer.Ordinal);
        public readonly List<string> Log = [];
        public bool NoLogin;
        public int Dies, TokenDies;

        public (int Code, string Output) Run(HubCall call)
        {
            if (call.Exe != "gh") return new ProcessHubCli().Run(call);
            lock (Log)
            {
                var a = call.Args;
                var isToken = a.Count >= 2 && a[0] == "auth" && a[1] == "token";
                if (isToken ? TokenDies > 0 : Dies > 0)
                {
                    if (isToken) TokenDies--; else Dies--;
                    return (-1073741502, ""); // 0xC0000142, said nothing, logged nothing
                }
                Log.Add(System.Text.Json.JsonSerializer.Serialize(a));
                if (isToken)
                {
                    if (NoLogin) return (1, "no oauth token found for github.com");
                    var i = a.ToList().IndexOf("--user");
                    return (0, i >= 0 ? $"fake-token-{a[i + 1]}" : "fake-token");
                }
                if (a.Count >= 3 && a[0] == "repo" && a[1] == "view")
                {
                    if (!Repos.TryGetValue(a[2], out var r)) return (1, $"GraphQL: Could not resolve to a Repository with the name '{a[2]}'. (repository)");
                    if (r.Visibility == "ERROR") return (1, "HTTP 502: Bad Gateway (https://api.github.com/graphql)");
                    if (r.Visibility == "ERROR_ONCE") { Repos[a[2]] = ("PRIVATE", r.Token); return (1, "HTTP 502: Bad Gateway (https://api.github.com/graphql)"); }
                    return (0, r.Visibility);
                }
                if (a.Count >= 3 && a[0] == "repo" && a[1] == "create")
                {
                    if (Repos.ContainsKey(a[2])) return (1, "GraphQL: Name already exists on this account (createRepository)");
                    Repos[a[2]] = (a.Contains("--private") ? "PRIVATE" : a.Contains("--internal") ? "INTERNAL" : "PUBLIC", call.Token ?? "");
                    return (0, $"https://github.com/{a[2]}\n");
                }
                return (1, "fake gh: unknown command " + string.Join(' ', a));
            }
        }
    }
    string? Tip(string bare) => Git(bare, "branch", "--list", DargRemote.Branch).Trim().Length > 0 ? Git(bare, "rev-parse", DargRemote.Branch).Trim() : null;

    string DargTip => Git(_repo, "rev-parse", DargRemote.Branch).Trim();

    [Fact]
    public void A_private_repo_pushes_to_origin()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "PRIVATE"));
        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.Equal("origin", target.Remote);
        var pushed = DargRemote.Push(_repo, _account, target, cli: _cli);
        Assert.True(pushed.Done, pushed.Note);
        Assert.Equal(DargTip, Tip(_origin));
        Assert.Null(Tip(_dargBare));
        Assert.DoesNotContain(GhCalls(), c => c.Contains("\"create\""));
        Assert.DoesNotContain(DargRemote.Name, Git(_repo, "remote").Split('\n', StringSplitOptions.TrimEntries));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_public_repo_makes_its_private_darg_repo_once_and_pushes_only_there(bool ssh)
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh));
        GitHubHas((_name, "PUBLIC"));
        var t0 = DateTime.UtcNow;

        var target = DargRemote.For(_repo, _account, now: t0, cli: _cli);
        Assert.Equal(DargRemote.Name, target.Remote);
        Assert.Contains($"Made the private {Owner}/{_name}-darg", target.Note);
        var made = GitHubNow()[$"{Owner}/{_name}-darg"]!;
        Assert.Equal("PRIVATE", (string?)made["visibility"]);
        Assert.Equal($"fake-token-{_account}", (string?)made["token"]); // made as the project's account
        // in origin's form: the SSH host alias, or HTTPS, carries over
        Assert.Equal(ssh ? $"git@github.com-thephilipwilson:{Owner}/{_name}-darg.git" : $"https://github.com/{Owner}/{_name}-darg.git",
            Git(_repo, "config", "--get", "remote.darg.url").Trim());

        var pushed = DargRemote.Push(_repo, _account, target, cli: _cli);
        Assert.True(pushed.Done, pushed.Note);
        Assert.Equal(DargTip, Tip(_dargBare));
        Assert.Null(Tip(_origin)); // never the public one

        // the next rounds, before and after the 10 minutes are up, use the remote it made
        foreach (var later in new[] { t0.AddMinutes(1), t0.AddMinutes(11) })
        {
            var again = DargRemote.For(_repo, _account, now: later, cli: _cli);
            Assert.Equal((DargRemote.Name, ""), (again.Remote, again.Note));
            // WOR-0374: its URL as git itself would use it, insteadOf applied, read with the remotes in one git call
            Assert.Equal(Git(_repo, "remote", "get-url", DargRemote.Name).Trim(), again.Url);
        }
        Assert.Single(GhCalls(), c => c.Contains("\"create\""));
        Assert.DoesNotContain(GhCalls(), c => c.Contains("\"switch\""));
    }

    /// <summary>The one case that runs the real adapter against tools/perf/fake_gh.py: a public repo's private darg repo made
    /// and pushed to, with the file of repos GitHub has and gh's log read back.</summary>
    [Fact]
    public void End_to_end_through_fake_gh_py_a_public_repo_gets_its_private_darg_repo()
    {
        GhThroughProcess();
        SetOrigin(Origin(ssh: false));
        GitHubHas((_name, "PUBLIC"));
        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.Equal(DargRemote.Name, target.Remote);
        Assert.Equal("PRIVATE", (string?)GitHubNow()[$"{Owner}/{_name}-darg"]!["visibility"]);
        Assert.Equal($"fake-token-{_account}", (string?)GitHubNow()[$"{Owner}/{_name}-darg"]!["token"]);
        var pushed = DargRemote.Push(_repo, _account, target, cli: _cli);
        Assert.True(pushed.Done, pushed.Note);
        Assert.Equal(DargTip, Tip(_dargBare));
        Assert.Null(Tip(_origin));
        Assert.Single(GhCalls(), c => c.Contains("\"create\""));
    }

    /// <summary>DAR-0006: the first Sync now's confirm says what would be made and added, and asking makes and adds nothing.</summary>
    [Theory]
    [InlineData(false, "Makes the private")]
    [InlineData(true, "Adds the private")]
    public void A_preview_says_what_a_public_repo_would_get_and_does_none_of_it(bool dargRepoThere, string says)
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        if (dargRepoThere) GitHubHas((_name, "PUBLIC"), (_name + "-darg", "PRIVATE")); else GitHubHas((_name, "PUBLIC"));

        var preview = DargRemote.Preview(_repo, _account, cli: _cli);

        Assert.Equal(DargRemote.Name, preview.Remote);
        Assert.StartsWith(says, preview.Note);
        Assert.Contains($"{Owner}/{_name}-darg", preview.Note);
        Assert.DoesNotContain(GhCalls(), c => c.Contains("\"create\""));
        Assert.Equal(dargRepoThere ? 2 : 1, GitHubNow().Count);
        Assert.DoesNotContain(DargRemote.Name, Git(_repo, "remote").Split('\n', StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void A_public_repo_whose_darg_repo_exists_adds_it_without_making_one()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "PUBLIC"), (_name + "-darg", "PRIVATE"));
        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.Equal(DargRemote.Name, target.Remote);
        Assert.StartsWith("Added the private", target.Note);
        Assert.DoesNotContain(GhCalls(), c => c.Contains("\"create\""));
    }

    [Fact]
    public void A_public_repo_whose_darg_repo_is_public_too_pushes_nowhere()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: false));
        GitHubHas((_name, "PUBLIC"), (_name + "-darg", "PUBLIC"));
        var pushed = DargRemote.Push(_repo, _account, cli: _cli);
        Assert.False(pushed.Done);
        Assert.Contains("is public too", pushed.Note);
        Assert.Null(Tip(_origin));
        Assert.Null(Tip(_dargBare));
    }

    public enum Unreadable { NotGitHub, GhFails, NoLogin, CantSeeIt }

    [Theory]
    [InlineData(Unreadable.NotGitHub)]
    [InlineData(Unreadable.GhFails)]
    [InlineData(Unreadable.NoLogin)]
    [InlineData(Unreadable.CantSeeIt)]
    public void A_visibility_that_cant_be_read_pushes_nowhere_and_says_why(Unreadable how)
    {
        using var gh = Gh(noLogin: how == Unreadable.NoLogin);
        if (how == Unreadable.NotGitHub)
        {
            var url = $"git@gitlab.com:{Owner}/{_name}.git";
            Git(_repo, "remote", "add", "origin", url);
            Git(_repo, "config", $"url.{_origin.Replace('\\', '/')}.insteadOf", url);
        }
        else SetOrigin(Origin(ssh: true));
        if (how == Unreadable.CantSeeIt) GitHubHas();
        else GitHubHas((_name, how == Unreadable.GhFails ? "ERROR" : "PRIVATE"));

        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.Null(target.Remote);
        Assert.Contains("committed here only", target.Note);
        if (how == Unreadable.NotGitHub) Assert.Contains("gitlab.com", target.Note);
        if (how == Unreadable.NoLogin) Assert.Contains($"no login for {_account}", target.Note);
        var pushed = DargRemote.Push(_repo, _account, target, cli: _cli);
        Assert.False(pushed.Done);
        Assert.Equal(target.Note, pushed.Note);
        Assert.Null(Tip(_origin));
        Assert.Null(Tip(_dargBare));
        Assert.DoesNotContain(GhCalls(), c => c.Contains("\"create\""));

        // the person's "this repo is private" tick sends it to origin
        Assert.Equal("origin", DargRemote.For(_repo, _account, markedPrivate: true, cli: _cli).Remote);
    }

    /// <summary>WOR-0338: a gh failing once (a loaded machine) is tried again, so the round still pushes.</summary>
    [Fact]
    public void A_visibility_read_that_fails_once_is_tried_again()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "ERROR_ONCE"));

        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.True(target.Remote == "origin", target.Note); // the note says why when it isn't
        Assert.Equal(2, GhCalls().Count(c => c.Contains("\"view\"") && c.Contains($"{Owner}/{_name}\"")));
    }

    /// <summary>WOR-0382: a gh that died before it ran (0xC0000142 on a loaded machine) is no answer, so it is run again
    /// and doesn't use up the tries a failing gh gets: three deaths, then the scripted failure, still reach origin.</summary>
    [Fact]
    public void A_gh_that_dies_before_it_runs_is_run_again_without_using_a_try()
    {
        using var gh = Gh(dies: 3);
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "ERROR_ONCE"));

        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.True(target.Remote == "origin", target.Note);
        Assert.Equal(0, _sim.Dies);
    }

    /// <summary>WOR-0382: a <c>gh auth token</c> that died before it ran isn't read as no login.</summary>
    [Fact]
    public void A_token_read_whose_gh_died_is_run_again()
    {
        using var gh = Gh(tokenDies: 2);
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "PRIVATE"));

        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.True(target.Remote == "origin", target.Note);
        Assert.Equal(0, _sim.TokenDies);
    }

    /// <summary>WOR-0382: which gh results are no answer at all.</summary>
    [Theory]
    [InlineData(-1073741502, "", true)]   // 0xC0000142, said nothing
    [InlineData(-1, "timed out", true)]
    [InlineData(1, "", false)]            // gh's own failure
    [InlineData(1, "HTTP 502: Bad Gateway", false)]
    [InlineData(-1073741502, "HTTP 502", false)]
    [InlineData(0, "PRIVATE", false)]
    public void What_counts_as_gh_never_answering(int code, string output, bool never) =>
        Assert.Equal(never, GitHub.NeverAnswered((code, output)));

    /// <summary>WOR-0338: a visibility gh couldn't read isn't kept for the 10 minutes a read is, so the next round reads
    /// it again rather than committing here only until they are up.</summary>
    [Fact]
    public void A_visibility_that_couldnt_be_read_is_read_again_by_the_next_round()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "ERROR"));
        var t0 = DateTime.UtcNow;
        Assert.Null(DargRemote.For(_repo, _account, now: t0, cli: _cli).Remote);

        GitHubHas((_name, "PRIVATE"));
        Assert.Equal("origin", DargRemote.For(_repo, _account, now: t0.AddMinutes(1), cli: _cli).Remote);
    }

    /// <summary>WOR-0338: a <c>gh auth token</c> that found no login isn't kept either: once gh has the login, the next
    /// round reads the visibility.</summary>
    [Fact]
    public void No_login_is_looked_for_again_by_the_next_round()
    {
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "PRIVATE"));
        using (Gh(noLogin: true)) Assert.Contains($"no login for {_account}", DargRemote.For(_repo, _account, cli: _cli).Note);
        using (Gh()) Assert.Equal("origin", DargRemote.For(_repo, _account, cli: _cli).Remote);
    }

    [Fact]
    public void A_public_repo_is_never_sent_to_origin_even_marked_private()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "PUBLIC"));
        Assert.Equal(DargRemote.Name, DargRemote.For(_repo, _account, markedPrivate: true, cli: _cli).Remote);
    }

    [Fact]
    public void A_repo_that_has_gone_public_stops_pushing_to_origin_once_read_again()
    {
        using var gh = Gh();
        SetOrigin(Origin(ssh: true));
        GitHubHas((_name, "PRIVATE"));
        var t0 = DateTime.UtcNow;
        Assert.True(DargRemote.Push(_repo, _account, now: t0, cli: _cli).Done);
        var first = DargTip;
        Assert.Equal(first, Tip(_origin));

        // made public on GitHub; a new commit on the darg branch
        GitHubHas((_name, "PUBLIC"));
        Git(_repo, "branch", "-f", DargRemote.Branch, Git(_repo, "commit-tree", "4b825dc642cb6eb9a060e54bf8d69288fbee4904", "-p", first, "-m", "more").Trim());

        // within the 10 minutes the last read stands
        Assert.Equal("origin", DargRemote.For(_repo, _account, now: t0.AddMinutes(5), cli: _cli).Remote);

        // past them it is read again: no push, and it says what to do
        var pushed = DargRemote.Push(_repo, _account, now: t0.AddMinutes(11), cli: _cli);
        Assert.False(pushed.Done);
        Assert.Contains($"{Owner}/{_name} is public now and its darg branch is on origin", pushed.Note);
        Assert.Contains("delete origin's darg branch", pushed.Note);
        Assert.Equal(first, Tip(_origin)); // origin keeps only what it had
        Assert.Null(Tip(_dargBare));
        Assert.DoesNotContain(GhCalls(), c => c.Contains("\"create\""));
        Assert.Equal(2, GhCalls().Count(c => c.Contains("\"view\"") && c.Contains($"{Owner}/{_name}\"")));
    }

    [Fact]
    public void No_remote_commits_only()
    {
        using var gh = Gh();
        var target = DargRemote.For(_repo, _account, cli: _cli);
        Assert.Null(target.Remote);
        Assert.Contains("no remote", target.Note);
        Assert.Empty(GhCalls());
    }

    [Theory]
    [InlineData("git@github.com-thephilipwilson:ThePhilipWilson/Darg.git", "git@github.com-thephilipwilson:ThePhilipWilson/Darg-darg.git")]
    [InlineData("git@github.com:Owner/Repo", "git@github.com:Owner/Repo-darg")]
    [InlineData("https://github.com/Owner/Repo.git", "https://github.com/Owner/Repo-darg.git")]
    [InlineData("https://github.com/Owner/Repo/", "https://github.com/Owner/Repo-darg")]
    [InlineData("ssh://git@github.com/Owner/Repo.git", "ssh://git@github.com/Owner/Repo-darg.git")]
    public void The_darg_url_keeps_origins_form(string origin, string darg) => Assert.Equal(darg, DargRemote.UrlFor(origin));

    /// <summary>A gh that runs tools/perf/fake_gh.py.</summary>
    static string MakeGh(string dir)
    {
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        var repoRoot = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repoRoot, "tools", "perf", "fake_gh.py"))) repoRoot = Path.GetDirectoryName(repoRoot.TrimEnd(Path.DirectorySeparatorChar))!;
        var fake = Path.Combine(repoRoot, "tools", "perf", "fake_gh.py");
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(dir, "gh.cmd");
            File.WriteAllText(cmd, $"@\"{python}\" \"{fake}\" %*\r\n");
            return cmd;
        }
        var sh = Path.Combine(dir, "gh");
        File.WriteAllText(sh, $"#!/bin/sh\nexec \"{python}\" \"{fake}\" \"$@\"\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }

    static string Git(string cwd, params string[] args)
    {
        var (o, e, code) = BoundedGit.Git(cwd, args, before: new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" });
        if (code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {e}");
        return o;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
