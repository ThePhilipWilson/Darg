using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;

namespace Darg.Desktop.Tests;

/// <summary>PER-0008: Settings' Sync part connects the settings repo. A local bare repo stands in for GitHub (git's insteadOf
/// points the repo's https URL at it) and fake gh says what GitHub has. Instance A connects first and makes the repo, instance B
/// then clones it: B ends up with A's theme and flows beside its own, a file both had is a conflict in the Sync panel's record,
/// and a public repo is refused.</summary>
public class SettingsRepoTests
{
    const string Account = "phil";

    static string Git(string cwd, params string[] args) => AutoSyncTests.Git(cwd, args);

    [AvaloniaFact]
    public async Task Connect_makes_the_repo_for_A_and_B_clones_it_with_a_conflict_kept_and_a_public_repo_refused()
    {
        var a = DargApp.Make("settings-repo-a");
        var b = DargApp.Make("settings-repo-b");
        var shared = Path.Combine(Sandbox.Root, "settings-repo-remote-" + Guid.NewGuid().ToString("N")[..8]); // git's objects are read-only, so a folder isn't reused
        var bare = Path.Combine(shared, "settings.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "-q", "-b", "main");
        var repos = Path.Combine(shared, "repos.json");
        File.WriteAllText(repos, new JsonObject { [$"{Account}/leaky"] = new JsonObject { ["visibility"] = "PUBLIC" } }.ToJsonString());
        var name = SettingsRepo.DefaultName(a.Home);
        Assert.Equal("darg-settings-home", name);
        var env = new Dictionary<string, string?>
        {
            ["FAKE_GH_REPOS"] = repos, ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = $"url.{bare.Replace(Path.DirectorySeparatorChar, '/')}.insteadOf",
            ["GIT_CONFIG_VALUE_0"] = $"https://github.com/{Account}/{name}.git",
        };
        foreach (var (k, v) in env) Environment.SetEnvironmentVariable(k, v);
        try
        {
            var dark = Themes.Dark.Id;
            var pop = Themes.Girlypop.Id;
            File.WriteAllText(SyncedFolder.File("settings.json", a.Home), $"{{\"theme\":\"{pop}\"}}");
            File.WriteAllText(SyncedFolder.File("profiles.md", a.Home), "# A's profiles\n");
            Directory.CreateDirectory(SyncedFolder.File("flows", a.Home));
            File.WriteAllText(SyncedFolder.File("flows/from-a.md", a.Home), "# From A\n");
            File.WriteAllText(SyncedFolder.File("profiles.md", b.Home), "# B's profiles\n");
            Directory.CreateDirectory(SyncedFolder.File("flows", b.Home));
            File.WriteAllText(SyncedFolder.File("flows/from-b.md", b.Home), "# From B\n");

            // A: a public repo is refused and leaves nothing, then the real name makes the private repo and pushes
            await a.Start();
            a.Be();
            a.Main.OpenSettingsCommand.Execute(null);
            var settings = a.Main.SettingsPage!;
            settings.SyncAccount = Account;
            settings.SyncRepo = "leaky";
            await settings.ConnectSyncCommand.ExecuteAsync(null);
            Assert.Contains("public", settings.SyncState, StringComparison.OrdinalIgnoreCase);
            Assert.False(SettingsRepo.IsConnected(a.Home));
            Assert.Null(SettingsRepo.Read(a.Home));
            Assert.False(Directory.Exists(Path.Combine(SyncedFolder.Path(a.Home), ".git")));

            settings.SyncRepo = name;
            await settings.ConnectSyncCommand.ExecuteAsync(null);
            Assert.True(SettingsRepo.IsConnected(a.Home), settings.SyncState);
            Assert.Equal(new SettingsRepo.Connection(Account, name), SettingsRepo.Read(a.Home));
            Assert.False(settings.CanConnect);
            Assert.Contains("private", File.ReadAllText(repos), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("settings.json", Git(bare, "ls-tree", "-r", "--name-only", "main"));
            Assert.Contains("flows/from-a.md", Git(bare, "ls-tree", "-r", "--name-only", "main"));
            // the connection is this machine's: outside synced/, and never pushed
            Assert.DoesNotContain("settings-repo.json", Git(bare, "ls-tree", "-r", "--name-only", "main"));
            a.Shot("settings-repo-a");

            // B: the repo is there, so it is cloned and B's own files are merged in
            await b.Start();
            b.Be();
            b.Main.OpenSettingsCommand.Execute(null);
            var bs = b.Main.SettingsPage!;
            bs.SyncAccount = Account;
            Assert.Equal(name, bs.SyncRepo);
            await bs.ConnectSyncCommand.ExecuteAsync(null);
            Assert.True(SettingsRepo.IsConnected(b.Home), bs.SyncState);
            var synced = SyncedFolder.Path(b.Home);
            Assert.Contains(pop, File.ReadAllText(Path.Combine(synced, "settings.json"))); // A's theme
            Assert.True(File.Exists(Path.Combine(synced, "flows", "from-a.md")));
            Assert.True(File.Exists(Path.Combine(synced, "flows", "from-b.md")));
            // profiles.md was on both sides, and differed: the repo's stays in the file, B's beside it, and the Sync panel's record lists it
            Assert.Equal("# A's profiles\n", File.ReadAllText(Path.Combine(synced, "profiles.md")));
            Assert.Equal("# B's profiles\n", File.ReadAllText(Path.Combine(synced, "profiles.mine.md")));
            var rows = SyncConflicts.List(synced);
            Assert.Equal("profiles.md", Assert.Single(rows).Path);
            Assert.Contains("flows/from-b.md", Git(bare, "ls-tree", "-r", "--name-only", "main")); // pushed, so A can have it
            Assert.Equal(Git(synced, "rev-parse", "HEAD"), Git(bare, "rev-parse", "main"));
            Assert.Contains("1 differed", bs.SyncState);
            b.Shot("settings-repo-b");
            Assert.DoesNotContain(dark, File.ReadAllText(Path.Combine(synced, "settings.json")));
        }
        finally
        {
            foreach (var k in env.Keys) Environment.SetEnvironmentVariable(k, null);
            b.Dispose();
            a.Dispose();
        }
    }

    /// <summary>WOR-0394: a git that dies before it runs (0xC0000142, nothing said, as on a machine short of memory) is run
    /// once more, so connecting still works; one that dies twice is refused with the step and exit code named.</summary>
    [AvaloniaFact]
    public void A_git_that_dies_before_it_runs_is_tried_once_more_and_a_second_death_names_the_step_and_code()
    {
        var a = DargApp.Make("settings-repo-dies-a");
        var b = DargApp.Make("settings-repo-dies-b");
        var shared = Path.Combine(Sandbox.Root, "settings-repo-dies-" + Guid.NewGuid().ToString("N")[..8]);
        var bare = Path.Combine(shared, "settings.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "-q", "-b", "main");
        // gh is the fake: a token, and the repo private; this test is about git
        var hub = new Darg.Core.Tests.FakeHubCli(c => c.Args[0] == "auth" ? (0, "fake-token") : (0, "PRIVATE"));
        var name = "darg-settings-dies-" + Guid.NewGuid().ToString("N")[..8]; // GitHub.Visibility's kept reads are per name
        var env = new Dictionary<string, string?>
        {
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = $"url.{bare.Replace(Path.DirectorySeparatorChar, '/')}.insteadOf",
            ["GIT_CONFIG_VALUE_0"] = $"https://github.com/{Account}/{name}.git",
        };
        foreach (var (k, v) in env) Environment.SetEnvironmentVariable(k, v);
        try
        {
            // the repo is there and private, as gh would say: this test is about git, so it asks gh only for the token
            GitHub.Saw(Account, name, Account, RepoVisibility.Private);
            // B: init dies every time: refused, saying which step and how it ended
            var dying = new FaultyGit().Die("init", 50);
            var refused = SettingsRepo.Connect(b.Home, Account, name, dying, hub, b.Services.Machine);
            Assert.False(refused.Connected);
            var inits = dying.Calls("init");
            Assert.True(inits == 2, $"init run {inits} times (tried once more, no more): {refused.Message}");
            Assert.Contains("git init exited 0xC0000142", refused.Message);
            Assert.False(SettingsRepo.IsConnected(b.Home));

            // A: init dies once, then runs: connected as if nothing happened (with a file to push, as a started Darg has)
            File.WriteAllText(SyncedFolder.File("settings.json", a.Home), $"{{\"theme\":\"{Themes.Girlypop.Id}\"}}");
            var dyingOnce = new FaultyGit().Die("init", 1);
            var connected = SettingsRepo.Connect(a.Home, Account, name, dyingOnce, hub, a.Services.Machine);
            Assert.True(connected.Connected, connected.Message);
            inits = dyingOnce.Calls("init");
            Assert.True(inits == 2, $"init run {inits} times: {connected.Message}");
            Assert.True(SettingsRepo.IsConnected(a.Home));

            // a failure git explains still names the step and code, and isn't run again
            Assert.False(SettingsRepo.Died((128, "fatal: nope")));
            Assert.Equal("git push exited 1: rejected", SettingsRepo.Why("git push", (1, "hint: x\nrejected\n")));
        }
        finally
        {
            foreach (var k in env.Keys) Environment.SetEnvironmentVariable(k, null);
            b.Dispose();
            a.Dispose();
        }
    }
}
