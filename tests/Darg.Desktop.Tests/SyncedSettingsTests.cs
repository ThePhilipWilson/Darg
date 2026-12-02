using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>PER-0001: the theme, Optimise tokens, model profiles and shared flows live in the instance's <c>synced/</c>
/// folder, and an instance laid out the old way has them moved in as Darg starts.</summary>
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
        var opened = new List<string>();
        var open = AgentsViewModel.OpenInShell;
        AgentsViewModel.OpenInShell = opened.Add;
        await app.Start();
        try
        {
            app.Shot("started");
            // moved, said in the footer, nothing left behind
            Assert.Contains("Moved settings.json, profiles.md and 1 file in flows/ into synced/.", app.Main.FooterLine);
            Assert.False(File.Exists(Path.Combine(app.Home, "settings.json")));
            Assert.False(File.Exists(Path.Combine(app.Home, "profiles.md")));
            Assert.False(Directory.Exists(Path.Combine(app.Home, "flows")));

            // Optimise tokens: read as the main view model is made, after the move (its field is set before the constructor's body)
            Assert.True(app.Main.Usage.OptimiseTokens, "Optimise tokens is read from synced/settings.json at start");
            Assert.True(TokenSaver.On);
            await app.Api("optimise-tokens", new { on = false });
            Assert.Contains("\"optimiseTokens\": false", File.ReadAllText(Path.Combine(synced, "settings.json")));

            // the theme: the one the app applies as it starts, and the one a switch saves
            ThemeManager.ApplySaved();
            Assert.Same(Themes.Girlypop, ThemeManager.Current);
            await app.Api("theme", new { theme = "light" });
            Assert.Contains("\"theme\": \"light\"", File.ReadAllText(Path.Combine(synced, "settings.json")));
            Assert.False(File.Exists(Path.Combine(app.Home, "settings.json")));

            // ✎ Profiles opens the moved file
            app.Agents.EditProfilesCommand.Execute(null);
            Assert.Equal(Path.Combine(synced, "profiles.md"), Assert.Single(opened));
            Assert.StartsWith("## Kept", File.ReadAllText(opened[0]));

            // the Flows list: the moved flow, the starters written beside it, and a new one dropped into synced/flows
            Assert.Contains(app.Agents.Flows, f => f.Name == "Solo" && f.File == Path.Combine(synced, "flows", "solo.md"));
            Assert.Contains(app.Agents.Flows, f => f.Name == FlowStore.FullSweepName && f.File!.StartsWith(Path.Combine(synced, "flows")));
            File.WriteAllText(Path.Combine(synced, "flows", "later.md"), "# Later\n\nMax rounds: 1\n\n## Builder\nBuild it.\n");
            app.Agents.ReloadFlows();
            Assert.Contains(app.Agents.Flows, f => f.Name == "Later");
            Assert.False(Directory.Exists(Path.Combine(app.Home, "flows")), "nothing writes the old flows folder again");
        }
        finally
        {
            AgentsViewModel.OpenInShell = open;
            TokenSaver.Set(false, app.Home);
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
