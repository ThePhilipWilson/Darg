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
}
