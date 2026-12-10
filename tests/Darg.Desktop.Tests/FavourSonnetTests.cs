using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0289: Favour Sonnet, ticked in Setup, is saved in the project's project.json and holds the pick to Standard
/// for an agent whose rule names Deep, without closing the project's agents.</summary>
public class FavourSonnetTests
{
    [AvaloniaFact]
    public async Task Ticked_in_Setup_it_is_saved_in_project_json_and_holds_a_deep_rule_to_standard()
    {
        using var app = DargApp.Make();
        File.WriteAllText(ModelProfiles.FilePath(app.Home), """
            # Model profiles

            ## Standard
            Model: sonnet

            ## Deep
            Model: opus
            Effort: high

            ## Rules
            - kind: card -> Deep
            """);
        await app.Start();

        var agents = app.Agents;
        app.Main.OpenSetupCommand.Execute(null);
        var setup = app.Main.Setup!;
        Assert.False(setup.Selected!.FavourSonnet);
        setup.Selected.FavourSonnet = true;
        setup.SaveCommand.Execute(null);

        Assert.Same(agents, app.Agents); // read as each agent starts: nothing closes
        Assert.True(app.Project.Config.FavourSonnet);
        var file = ProjectFile.Read(ProjectFile.PathIn(Path.Combine(app.Repo, ".darg"))).File!;
        Assert.True(file.FavourSonnet);

        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Prompts().Count > 0, "the agent to be sent its prompt");
        Assert.Equal("Standard", Assert.Single(app.Agents.Agents).Profile);
    }

    /// <summary>QA round 1: under the starter profiles (Otherwise: default, no flow rule) a flow's working stage ran on
    /// the person's own settings, which may be Opus; with Favour Sonnet it starts on Standard.</summary>
    [AvaloniaTheory]
    [InlineData(false, "")]
    [InlineData(true, "Standard")]
    public async Task A_flow_stage_under_the_starter_profiles_starts_on_standard_when_the_project_favours_it(bool favour, string expected)
    {
        // a folder per case: the second case deleting the first's while its processes still let go failed on a loaded machine
        using var app = DargApp.Make($"Flow_stage_starts_on_standard_{(favour ? "favoured" : "not_favoured")}");
        File.WriteAllText(ModelProfiles.FilePath(app.Home), ModelProfiles.Starter);
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        app.Project.Config.FavourSonnet = favour ? true : null; // read as each agent starts
        var flow = app.Agents.Flows.First();
        Assert.NotEqual("QA", flow.Stages[0].Role, StringComparer.OrdinalIgnoreCase);

        await app.Api("run-flow", new { project = "proj", card = card.Id, flow = flow.Name });

        await app.Until(() => app.Prompts().Count > 0, "the first stage to be sent its prompt");
        Assert.Equal(expected, Assert.Single(app.Agents.Agents).Profile);
    }
}
