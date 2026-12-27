using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class SyncedSettingsTests
{
    [AvaloniaFact]
    public async Task An_old_instance_folder_moves_into_synced_and_every_setting_reads_from_there()
    {
        using var app = DargApp.Make();
        File.WriteAllText(Path.Combine(app.Home, "settings.json"), """{ "theme": "girlypop", "optimiseTokens": true }""");
        File.WriteAllText(Path.Combine(app.Home, "profiles.md"), "## Kept\nModel: sonnet\nUse for: anything\n");
        Directory.CreateDirectory(Path.Combine(app.Home, "flows"));
        File.WriteAllText(Path.Combine(app.Home, "flows", "solo.md"), "# Solo\n\nMax rounds: 1\n\n## Builder\nBuild what the task says.\n");
        var synced = SyncedFolder.Path(app.Home);
        await app.Start();
        try
        {
            app.Shot("started");
            Assert.Contains("Moved settings.json, profiles.md and 1 file in flows/ into synced/.", app.Main.FooterLine);
            Assert.False(File.Exists(Path.Combine(app.Home, "settings.json")));
            Assert.False(File.Exists(Path.Combine(app.Home, "profiles.md")));
            Assert.False(Directory.Exists(Path.Combine(app.Home, "flows")));

            Assert.True(app.Main.Usage.OptimiseTokens, "Optimise tokens is read from synced/settings.json at start");
            Assert.True(TokenSaver.On);
            await app.Api("optimise-tokens", new { on = false });
            Assert.Contains("\"optimiseTokens\": false", File.ReadAllText(Path.Combine(synced, "settings.json")));

            ThemeManager.ApplySaved(app.Home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
            Assert.Same(Themes.Girlypop, ThemeManager.Current);
            await app.Api("theme", new { theme = "light" });
            Assert.Contains("\"theme\": \"light\"", File.ReadAllText(Path.Combine(synced, "settings.json")));
            Assert.False(File.Exists(Path.Combine(app.Home, "settings.json")));

            app.Agents.EditProfilesCommand.Execute(null);
            Assert.Equal(Path.Combine(synced, "profiles.md"), Assert.Single(app.Shell.Opened));
            Assert.StartsWith("## Kept", File.ReadAllText(app.Shell.Opened[0]));

            Assert.Contains(app.Agents.Flows, f => f.Name == "Solo" && f.File == Path.Combine(synced, "flows", "solo.md"));
            Assert.Contains(app.Agents.Flows, f => f.Name == FlowStore.FullSweepName && f.File!.StartsWith(Path.Combine(synced, "flows")));
            File.WriteAllText(Path.Combine(synced, "flows", "later.md"), "# Later\n\nMax rounds: 1\n\n## Builder\nBuild it.\n");
            app.Agents.ReloadFlows();
            Assert.Contains(app.Agents.Flows, f => f.Name == "Later");
            Assert.False(Directory.Exists(Path.Combine(app.Home, "flows")), "nothing writes the old flows folder again");
        }
        finally
        {
            TokenSaver.Set(false, app.Home, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
            ThemeManager.Apply(Themes.Dark);
        }
    }

    [AvaloniaFact]
    public async Task A_new_instance_moves_nothing_and_says_nothing()
    {
        using var app = DargApp.Make();
        await app.Start();
        Assert.DoesNotContain("synced/", app.Main.FooterLine);
        Assert.False(File.Exists(Path.Combine(app.Home, "settings.json")));
    }
}
