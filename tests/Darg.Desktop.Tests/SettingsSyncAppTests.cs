using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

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
        var name = "darg-settings-sync-" + Guid.NewGuid().ToString("N")[..8];
        var url = $"https://github.com/{Account}/{name}.git";
        var env = new Dictionary<string, string?>
        {
            ["FAKE_GH_REPOS"] = repos, ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = $"url.{bare.Replace(Path.DirectorySeparatorChar, '/')}.insteadOf", ["GIT_CONFIG_VALUE_0"] = url,
            ["DARG_SYNC_SECONDS"] = "3600", ["DARG_SYNC_GAP_MS"] = "0", ["DARG_SYNC_QUIET_MS"] = "300",
        };
        foreach (var (k, v) in env) Environment.SetEnvironmentVariable(k, v);
        string Subjects() { try { return Git(bare, "log", "--format=%s", "main"); } catch (InvalidOperationException) { return ""; } }
        try
        {
            await a.Start();
            a.Be();
            a.Main.OpenSettingsCommand.Execute(null);
            var settings = a.Main.SettingsPage!;
            settings.SyncAccount = Account;
            settings.SyncRepo = name;
            await settings.ConnectSyncCommand.ExecuteAsync(null);
            Assert.True(SettingsRepo.IsConnected(a.Home), settings.SyncState);
            string AState() => $"A: {a.Main.SettingsSyncState?.Kind} ({a.Main.SettingsSyncState?.Text}), running {a.Main.SettingsSyncRunning}; Settings: {settings.SyncState}";
            await a.Until(() => a.Main.SettingsSyncState?.Kind == SyncKind.Synced && !a.Main.SettingsSyncRunning, "A's first settings round", AState, DargApp.GitWorkSeconds);
            Assert.Contains($"Connected to {Account}/{name}. Synced", settings.SyncState);

            b.Be();
            var connected = SettingsRepo.Connect(b.Home, Account, name, Darg.Core.Git.GitRunner.Default.Git, Darg.Core.Git.Adapters.HubClis.Real, b.Services.Machine);
            Assert.True(connected.Connected, connected.Message);
            Assert.Empty(connected.Conflicts);
            await b.Start();
            b.Be();
            await b.Until(() => b.Main.SettingsSyncState is not null && !b.Main.SettingsSyncRunning, "B's pull on open",
                () => $"B: {b.Main.SettingsSyncState?.Kind} ({b.Main.SettingsSyncState?.Text}), running {b.Main.SettingsSyncRunning}", DargApp.GitWorkSeconds);
            Assert.NotEqual(SyncKind.Conflict, b.Main.SettingsSyncState!.Kind);

            a.Be();
            Assert.Null(a.Main.SetTheme(Themes.Girlypop));
            await a.Until(() => Subjects().Contains("Darg settings: theme"), "A's theme committed and pushed", AState, DargApp.GitWorkSeconds);
            Assert.Contains("girlypop", Git(bare, "show", "main:settings.json"));
            var aSynced = SyncedFolder.Path(a.Home);
            Assert.Contains("Machine: ", Git(aSynced, "log", "-1", "--format=%B", "--", "settings.json"));

            b.Be();
            ThemeManager.Apply(Themes.Dark);
            var bSynced = SyncedFolder.Path(b.Home);
            Assert.DoesNotContain("girlypop", ReadOr(Path.Combine(bSynced, "settings.json")));
            b.Main.WindowActive = false;
            b.Main.WindowActive = true;
            await b.Until(() => ThemeManager.Current == Themes.Girlypop, "A's theme on B after B's next pull",
                () => $"B: {b.Main.SettingsSyncState?.Kind} ({b.Main.SettingsSyncState?.Text}), running {b.Main.SettingsSyncRunning}", DargApp.GitWorkSeconds);
            Assert.Contains("theme Girlypop", b.Main.SyncedApplied);
            Assert.Contains("girlypop", File.ReadAllText(Path.Combine(bSynced, "settings.json")));
            b.Shot("b-after-pull");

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
