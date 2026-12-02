using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0263: agents nearly always went to Opus. Haiku was asked only for "the cheapest that can do it well" and
/// read every card agent's job as the card's words alone, so a QA run on a big card went to Opus as its worker did.
/// Now the pick is told what a card's agent does, and the agents and agent API commands say the model and profile.</summary>
public class ProfilePickTests
{
    const string HowToCheck = "\n\n## How to check\n\nOpen the app and look at the logo.\n";

    [AvaloniaFact]
    public async Task A_QA_runs_pick_is_told_it_checks_work_and_the_API_says_its_model()
    {
        using var app = DargApp.Make();
        using var turns = app.HoldTurns();
        var card = app.Card("rework the sync design", "QA Ready", "Sync across machines." + HowToCheck);
        await app.Start();
        await app.Api("qa-all", new { project = "proj" });
        var qa = app.Agents.Agents.Single(a => a.CardId == card.Id && a.Purpose == AgentPurposes.Qa);
        await app.Until(() => qa.Profile.Length > 0, "the QA agent's profile to be picked");

        var pick = Assert.Single(app.ClaudeCalls(), c => (string?)c["kind"] == "ask" && ((string?)c["text"])?.Contains("profile") == true);
        var question = (string)pick["text"]!;
        Assert.Contains("What the agent does: checks work another agent has already done", question);
        Assert.Contains(ModelProfiles.HowToPick, question);
        Assert.Contains("rework the sync design", question);

        // fake Haiku answers Standard: sonnet, medium, as the starter profiles have it
        var listed = JsonNode.Parse(await app.Api("agents", new { project = "proj" }))!.AsArray().Single(a => (string?)a!["id"] == qa.Id)!;
        Assert.Equal(("sonnet", "medium", "Standard"), ((string?)listed["model"], (string?)listed["effort"], (string?)listed["profile"]));
        var one = JsonNode.Parse(await app.Api("agent", new { id = qa.Id }))!;
        Assert.Equal(("sonnet", "Standard"), ((string?)one["model"], (string?)one["profile"]));
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_work_agents_pick_reads_the_card_without_a_purpose_line()
    {
        using var app = DargApp.Make();
        using var turns = app.HoldTurns();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = Assert.Single(app.Agents.Agents);
        await app.Until(() => agent.Profile.Length > 0, "the agent's profile to be picked");

        var question = (string)Assert.Single(app.ClaudeCalls(), c => (string?)c["kind"] == "ask" && ((string?)c["text"])?.Contains("profile") == true)["text"]!;
        Assert.DoesNotContain("What the agent does", question);
        Assert.Contains(ModelProfiles.HowToPick, question);
        turns.Release();
        Assert.Equal("", app.Crashes());
    }
}
