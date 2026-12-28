using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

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

        Assert.Same(agents, app.Agents);
        Assert.True(app.Project.Config.FavourSonnet);
        var file = ProjectFile.Read(ProjectFile.PathIn(Path.Combine(app.Repo, ".darg")), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.True(file.FavourSonnet);

        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Prompts().Count > 0, "the agent to be sent its prompt");
        Assert.Equal("Standard", Assert.Single(app.Agents.Agents).Profile);
    }

    [AvaloniaTheory]
    [InlineData(false, "")]
    [InlineData(true, "Standard")]
    public async Task A_flow_stage_under_the_starter_profiles_starts_on_standard_when_the_project_favours_it(bool favour, string expected)
    {
        using var app = DargApp.Make($"Flow_stage_starts_on_standard_{(favour ? "favoured" : "not_favoured")}");
        File.WriteAllText(ModelProfiles.FilePath(app.Home), ModelProfiles.Starter);
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        app.Project.Config.FavourSonnet = favour ? true : null;
        var flow = app.Agents.Flows.First();
        Assert.NotEqual("QA", flow.Stages[0].Role, StringComparer.OrdinalIgnoreCase);

        await app.Api("run-flow", new { project = "proj", card = card.Id, flow = flow.Name });

        await app.Until(() => app.Prompts().Count > 0, "the first stage to be sent its prompt");
        Assert.Equal(expected, Assert.Single(app.Agents.Agents).Profile);
    }
}
