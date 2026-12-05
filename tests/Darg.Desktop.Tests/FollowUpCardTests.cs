using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0303: card agents are told to make a backlog card (through the API's new-card, in their own project)
/// for each piece of work they leave undone and to name it in their report; QA agents for what they notice outside the card.</summary>
public class FollowUpCardTests
{
    const string HowToCheck = "\n\n## How to check\n\nOpen the board and look at the logo.\n";

    [AvaloniaFact]
    public async Task A_card_agent_is_told_to_make_follow_up_cards_in_its_project_and_list_them_in_its_report()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();

        await app.Api("work-on", new { project = "proj", card = card.Id });

        await app.Until(() => app.Prompts().Count > 0, "the agent to be sent its prompt");
        var prompt = app.Prompts()[0];
        Assert.Contains(FollowUpCards.Rules("proj", card.Id), prompt);
        Assert.Contains("$DARG_API/new-card", prompt);
        Assert.Contains($"a follow-up from {card.Id}", prompt);
        Assert.Contains("make none and say Left: None", prompt);
        // the done report's Left section names them
        Assert.Contains("each with the id of the follow-up card you made for it", prompt);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_flow_stage_on_a_card_is_told_too_and_names_them_in_its_last_message()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        var flow = app.Agents.Flows.First();

        await app.Api("run-flow", new { project = "proj", card = card.Id, flow = flow.Name });

        await app.Until(() => app.Prompts().Count > 0, "the first stage to be sent its prompt");
        Assert.Contains(FollowUpCards.Rules("proj", card.Id), app.Prompts()[0]);
        Assert.Contains("always in your last message", app.Prompts()[0]);
    }

    [AvaloniaFact]
    public async Task QA_agents_make_follow_up_cards_only_for_what_is_outside_the_card()
    {
        using var app = DargApp.Make();
        var card = app.Card("to check", "QA Ready", "The check." + HowToCheck);
        await app.Start();

        await app.Api("run-qa", new { project = "proj", card = card.Id });

        await app.Until(() => app.Prompts().Count > 0, "the QA agent to be sent its prompt");
        var prompt = app.Prompts()[0];
        Assert.Contains(FollowUpCards.QaRules("proj", card.Id), prompt);
        Assert.Contains("never a follow-up card", prompt);
    }
}
