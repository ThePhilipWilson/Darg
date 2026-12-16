using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>PER-0009: the settings repo kept synced. Two instances on one bare repo (git's insteadOf points the repo's https
/// URL at it, fake gh plays GitHub, as in <see cref="SettingsRepoTests"/>): A connects from Settings, B connects and opens
/// (its pull on open runs before the last project is picked). A theme picked on A is committed and pushed by itself
/// ("Darg settings: theme") and shows on B after B's next pull (a focus), with no restart; a change A makes while the repo
/// can't be reached is committed, Settings says it waits, and it goes once the repo answers again.</summary>
public class SettingsSyncAppTests
{
    const string Account = "phil";

    static string Git(string cwd, params string[] args) => AutoSyncTests.Git(cwd, args);

    static string ReadOr(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    [AvaloniaFact]
    public async Task A_theme_picked_on_A_shows_on_B_after_its_next_pull_and_an_offline_change_pushes_once_back()
    {
        var a = DargApp.Make("settings-sync-a");
        var b = DargApp.Make("settings-sync-b");
        var shared = Path.Combine(Sandbox.Root, "settings-sync-remote-" + Guid.NewGuid().ToString("N")[..8]);
        var bare = Path.Combine(shared, "settings.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "-q", "-b", "main");
        var repos = Path.Combine(shared, "repos.json");
        File.WriteAllText(repos, "{}");
        // a name of its own: GitHub.Visibility keeps what it read for 10 minutes in the process, and SettingsRepoTests uses
        // the default name, so sharing it made that test find this one's repo already there
        var name = "darg-settings-sync-" + Guid.NewGuid().ToString("N")[..8];
        var url = $"https://github.com/{Account}/{name}.git";
        var env = new Dictionary<string, string?>
        {
            ["FAKE_GH_REPOS"] = repos, ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = $"url.{bare.Replace(Path.DirectorySeparatorChar, '/')}.insteadOf", ["GIT_CONFIG_VALUE_0"] = url,
            // rounds come from changes, focus and connecting here, not the timer; focus may start one at once
            ["DARG_SYNC_SECONDS"] = "3600", ["DARG_SYNC_GAP_MS"] = "0", ["DARG_SYNC_QUIET_MS"] = "300",
        };
        foreach (var (k, v) in env) Environment.SetEnvironmentVariable(k, v);
        string Subjects() { try { return Git(bare, "log", "--format=%s", "main"); } catch (InvalidOperationException) { return ""; } } // no main until pushed
        try
        {
            // A: connected from Settings, then kept synced: what starting wrote (the starter flows) goes up by itself
            await a.Start();
            a.Be();
            a.Main.OpenSettingsCommand.Execute(null);
            var settings = a.Main.SettingsPage!;
            settings.SyncAccount = Account;
            settings.SyncRepo = name;
            await settings.ConnectSyncCommand.ExecuteAsync(null);
            Assert.True(SettingsRepo.IsConnected(a.Home), settings.SyncState);
            // WOR-0394: each wait on a round is git work, given DargApp.GitWorkSeconds and saying the round's state at a timeout
            string AState() => $"A: {a.Main.SettingsSyncState?.Kind} ({a.Main.SettingsSyncState?.Text}), running {a.Main.SettingsSyncRunning}; Settings: {settings.SyncState}";
            await a.Until(() => a.Main.SettingsSyncState?.Kind == SyncKind.Synced && !a.Main.SettingsSyncRunning, "A's first settings round", AState, DargApp.GitWorkSeconds);
            Assert.Contains($"Connected to {Account}/{name}. Synced", settings.SyncState);

            // B: connected before it opens, so opening pulls first
            b.Be();
            var connected = SettingsRepo.Connect(b.Home, Account, name, Darg.Core.Git.GitRunner.Default.Git, Darg.Core.Git.Adapters.HubClis.Real, b.Services.Machine);
            Assert.True(connected.Connected, connected.Message);
            Assert.Empty(connected.Conflicts);
            await b.Start();
            b.Be();
            await b.Until(() => b.Main.SettingsSyncState is not null && !b.Main.SettingsSyncRunning, "B's pull on open",
                () => $"B: {b.Main.SettingsSyncState?.Kind} ({b.Main.SettingsSyncState?.Text}), running {b.Main.SettingsSyncRunning}", DargApp.GitWorkSeconds);
            Assert.NotEqual(SyncKind.Conflict, b.Main.SettingsSyncState!.Kind);

            // A picks a theme: committed with a message saying so, and pushed, with nobody asking
            a.Be();
            Assert.Null(a.Main.SetTheme(Themes.Girlypop));
            await a.Until(() => Subjects().Contains("Darg settings: theme"), "A's theme committed and pushed", AState, DargApp.GitWorkSeconds);
            Assert.Contains("girlypop", Git(bare, "show", "main:settings.json"));
            var aSynced = SyncedFolder.Path(a.Home);
            Assert.Contains("Machine: ", Git(aSynced, "log", "-1", "--format=%B", "--", "settings.json"));

            // B shows its own theme until its next pull, which a focus starts; then the pulled theme shows, without a restart
            b.Be();
            ThemeManager.Apply(Themes.Dark); // the theme is one per process: stand B's screen back on its own
            var bSynced = SyncedFolder.Path(b.Home);
            Assert.DoesNotContain("girlypop", ReadOr(Path.Combine(bSynced, "settings.json"))); // none yet if B never set one
            b.Main.WindowActive = false;
            b.Main.WindowActive = true;
            await b.Until(() => ThemeManager.Current == Themes.Girlypop, "A's theme on B after B's next pull",
                () => $"B: {b.Main.SettingsSyncState?.Kind} ({b.Main.SettingsSyncState?.Text}), running {b.Main.SettingsSyncRunning}", DargApp.GitWorkSeconds);
            Assert.Contains("theme Girlypop", b.Main.SyncedApplied);
            Assert.Contains("girlypop", File.ReadAllText(Path.Combine(bSynced, "settings.json")));
            b.Shot("b-after-pull");

            // A offline: the repo's URL goes nowhere. A change is committed here, and Settings says it waits to go
            a.Be();
            await a.Until(() => !a.Main.SettingsSyncRunning, "A's rounds done", AState, DargApp.GitWorkSeconds);
            Git(aSynced, "remote", "set-url", "origin", Path.Combine(shared, "gone", "settings.git"));
            ThemeManager.Apply(Themes.Girlypop);
            Assert.Null(a.Main.SetTheme(Themes.Light));
            await a.Until(() => a.Main.SettingsSyncState is { Kind: SyncKind.Offline, Ahead: > 0 } && !a.Main.SettingsSyncRunning, "A's change committed while offline", AState, DargApp.GitWorkSeconds);
            Assert.DoesNotContain("light", Git(bare, "show", "main:settings.json"));
            Assert.StartsWith("Darg settings: theme", Git(aSynced, "log", "-1", "--format=%s"));
            await a.Until(() => settings.SyncState.Contains("Offline · ") && settings.SyncState.Contains("to push: "), "Settings saying the change waits", AState, DargApp.GitWorkSeconds);
            a.Shot("a-offline");

            // the repo answers again: the next round (a focus) pushes it
            Git(aSynced, "remote", "set-url", "origin", url);
            a.Main.WindowActive = false;
            a.Main.WindowActive = true;
            await a.Until(() => Git(bare, "show", "main:settings.json").Contains("light"), "A's offline change pushed once the repo is back", AState, DargApp.GitWorkSeconds);
            await a.Until(() => a.Main.SettingsSyncState?.Kind == SyncKind.Synced && !a.Main.SettingsSyncRunning, "A synced again", AState, DargApp.GitWorkSeconds);
            await a.Until(() => settings.SyncState.Contains("Synced"), "Settings saying synced", AState, DargApp.GitWorkSeconds);
            Assert.Equal(Git(aSynced, "rev-parse", "HEAD"), Git(bare, "rev-parse", "main"));
            foreach (var s in Subjects().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Assert.Null(SyncRound.Refuses(s));
        }
        finally
        {
            foreach (var k in env.Keys) Environment.SetEnvironmentVariable(k, null);
            b.Dispose();
            a.Dispose();
        }
    }
}
