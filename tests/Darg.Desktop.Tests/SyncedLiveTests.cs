using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Platform.Adapters;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>PER-0007: a file in <c>synced/</c> changed from outside the app (a pull from the settings repo, as another
/// machine's change arrives) shows without a restart, and <c>last-open.json</c> changes nothing while Darg runs.</summary>
public class SyncedLiveTests
{
    [AvaloniaFact]
    public async Task Synced_files_changed_from_outside_apply_while_open_and_last_open_does_not()
    {
        using var ntfy = new FakeNtfy();
        using var app = DargApp.Make();
        var synced = SyncedFolder.Path(app.Home);
        Directory.CreateDirectory(synced);
        NtfySettings.Save(DiskFileStore.Instance, new PushConfig { Server = ntfy.Url, Topic = "darg-old" }, app.Home);
        var card = app.Card("ship the thing", "QA Ready", "Ship the thing.");
        await app.Start();
        try
        {
            await app.Until(() => ntfy.StreamCount > 0, "Darg listening on the old topic");
            Assert.Same(Themes.Dark, ThemeManager.Current);
            Assert.False(app.Main.Usage.OptimiseTokens);
            Assert.DoesNotContain(app.Agents.Flows, f => f.Name == "Pulled");
            app.Main.OpenSettingsCommand.Execute(null);
            var settings = app.Main.SettingsPage!;
            Assert.Equal("darg-old", settings.PushTopic);

            // last-open.json alone: nothing on screen changes, and nothing is applied (after what starting wrote has settled:
            // the starter flows)
            await DargApp.Settle((int)SyncedWatch.Quiet.TotalMilliseconds + 600);
            var startApplied = app.Main.SyncedApplied;
            Assert.DoesNotContain("theme", startApplied);
            var section = app.Project.Section;
            var selected = app.Main.Selected;
            File.WriteAllText(Path.Combine(synced, "last-open.json"),
                """{ "project": "other", "section": "Reports", "machine": "the Mac", "time": "2099-01-01T00:00:00Z" }""");
            await DargApp.Settle((int)SyncedWatch.Quiet.TotalMilliseconds + 600);
            Assert.Equal(startApplied, app.Main.SyncedApplied);
            Assert.Equal(section, app.Project.Section);
            Assert.Same(selected, app.Main.Selected);
            Assert.Same(Themes.Dark, ThemeManager.Current);

            // the theme and Optimise tokens: settings.json written as a pull writes it
            File.WriteAllText(Path.Combine(synced, "settings.json"), """{ "theme": "light", "optimiseTokens": true }""");
            await app.Until(() => ThemeManager.Current == Themes.Light, "the theme from synced/settings.json");
            await app.Until(() => app.Main.Usage.OptimiseTokens, "the Optimise tokens toggle flipped on");
            Assert.True(TokenSaver.On);
            Assert.Contains(settings.Themes, t => t.IsCurrent && t.Theme == Themes.Light);
            Assert.Contains("\"optimiseTokens\": true", File.ReadAllText(Path.Combine(synced, "settings.json")));
            app.Shot("theme-and-optimise");

            // a new shared flow is listed
            File.WriteAllText(Path.Combine(synced, "flows", "pulled.md"), "# Pulled\n\nMax rounds: 1\n\n## Builder\nBuild it.\n");
            await app.Until(() => app.Agents.Flows.Any(f => f.Name == "Pulled"), "the pulled flow in the Flows list");

            // a new ntfy topic: pushes go there
            var streams = ntfy.StreamCount;
            File.WriteAllText(Path.Combine(synced, "ntfy.json"), $$"""{ "server": "{{ntfy.Url}}", "topic": "darg-new" }""");
            await app.Until(() => app.Main.PushConfig?.Topic == "darg-new", "phone notifications restarted on the new topic");
            await app.Until(() => ntfy.StreamCount > streams, "Darg listening on the new topic");
            Assert.Contains("darg-new-reply", ntfy.Streams.Last());
            Assert.Equal("darg-new", settings.PushTopic);
            await app.Api("to-attention", new { project = "proj", card = card.Id, question = "Ship it?",
                options = new[] { "Not yet → back: more work", "Yes (recommended) → done: it works" }, context = "tests pass" });
            await app.Until(() => ntfy.Snapshot().Any(m => m["actions"] is not null), "the decision sent to ntfy");
            Assert.All(ntfy.Snapshot(), m => Assert.Equal("darg-new", (string?)m["topic"]));

            // Darg's own save coming back through the watcher changes nothing more
            var applied = app.Main.SyncedApplied;
            await app.Api("optimise-tokens", new { on = false });
            await DargApp.Settle((int)SyncedWatch.Quiet.TotalMilliseconds + 600);
            Assert.False(app.Main.Usage.OptimiseTokens);
            Assert.Equal(applied, app.Main.SyncedApplied);

            // and last-open.json again, after all that: still nothing
            File.WriteAllText(Path.Combine(synced, "last-open.json"),
                """{ "project": "other", "section": "Board", "machine": "the Mac", "time": "2099-01-02T00:00:00Z" }""");
            await DargApp.Settle((int)SyncedWatch.Quiet.TotalMilliseconds + 600);
            Assert.Equal(applied, app.Main.SyncedApplied);
            Assert.Equal(section, app.Project.Section);
            Assert.Same(Themes.Light, ThemeManager.Current);
            Assert.Equal("", app.Crashes());
        }
        finally
        {
            TokenSaver.Set(false, app.Home);
            ThemeManager.Apply(Themes.Dark);
        }
    }

    [AvaloniaFact]
    public async Task A_changed_project_list_tells_Setup()
    {
        using var app = DargApp.Make();
        await app.Start();
        var told = 0;
        app.Main.SyncedProjectsChanged += () => told++;
        File.WriteAllText(SyncedFolder.File("projects.json", app.Home), """{ "projects": [] }""");
        await app.Until(() => told > 0, "Setup told the synced project list changed");
    }

    [AvaloniaFact]
    public async Task An_open_Setup_lists_a_project_that_arrives_in_the_synced_list()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Main.OpenSetupCommand.Execute(null);
        await DargApp.Settle();
        var setup = app.Main.Setup!;
        Assert.Empty(setup.OtherMachine);
        var list = new ProjectList
        {
            Projects = [new SyncedProject { Id = "delta", Name = "Delta", Repos = [new SyncedRepo { Name = "delta-app", Remote = "https://github.com/example-studio/delta-app.git" }] }],
        };
        Directory.CreateDirectory(Path.GetDirectoryName(SyncedProjects.FilePath(app.Home))!);
        File.WriteAllText(SyncedProjects.FilePath(app.Home), System.Text.Json.JsonSerializer.Serialize(list,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        await app.Until(() => setup.OtherMachine.Any(r => r.Listed.Id == "delta"), "Setup lists the project that arrived, without reopening");
        Assert.True(setup.HasOtherMachine);
        Assert.Equal("", app.Crashes());
    }
}
