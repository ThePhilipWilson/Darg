using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class CardWorkTests
{
    const string HowToCheck = "\n\n## How to check\n\nOpen the board and look at the logo.\n";

    [AvaloniaFact]
    public async Task Work_on_starts_an_agent_on_the_card_and_leaves_you_on_the_board()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do", "The logo's edges are jagged.");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        await app.Api("work-on", new { project = "proj", card = card.Id });

        var agent = Assert.Single(app.Agents.Agents);
        Assert.Equal(card.Id, agent.CardId);
        Assert.Equal(AgentPurposes.Work, agent.Purpose);
        Assert.Equal(Section.Board, app.Project.Section);
        Assert.Equal("In Progress", app.Read(card.Id).Status);
        await app.Until(() => app.Prompts().Count > 0, "the agent to be sent its prompt");
        var prompt = app.Prompts()[0];
        Assert.Contains(card.Id, prompt);
        Assert.Contains("Card file:", prompt);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task An_agent_links_back_to_its_card()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = Assert.Single(app.Agents.Agents);
        Assert.True(agent.HasCard);
        Assert.Contains(card.Id, agent.CardLabel);

        await app.Api("show", new { project = "proj", section = "Agents" });
        Assert.Equal(Section.Agents, app.Project.Section);
        agent.ShowCardCommand.Execute(null);

        Assert.Equal(Section.Board, app.Project.Section);
        Assert.Equal(card.Id, app.Project.Board!.Editor?.CardId);
    }

    [AvaloniaFact]
    public async Task A_card_agent_is_started_with_the_protocol_and_its_folders()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "start"), "the agent's process to start");

        var args = app.ClaudeCalls().First(c => (string?)c["kind"] == "start")["args"]!.AsArray().Select(a => (string)a!).ToList();
        Assert.Contains("--permission-prompt-tool", args);
        Assert.Equal("stdio", args[args.IndexOf("--permission-prompt-tool") + 1]);
        Assert.Equal("stream-json", args[args.IndexOf("--input-format") + 1]);
        var dirs = args.Select((a, i) => (a, i)).Where(x => x.a == "--add-dir").Select(x => Path.GetFullPath(args[x.i + 1])).ToList();
        var project = Path.Combine(app.Repo, ".darg");
        foreach (var folder in new[] { "reports", "mistakes" })
            Assert.Contains(dirs, d => d.StartsWith(Path.Combine(project, folder), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(dirs, d => d.StartsWith(Path.Combine(project, "artifacts"), StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task A_short_turn_ends_without_a_notification()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.ForCard(card.Id)!;
        await app.Until(() => agent.State == AgentState.Idle || !app.Agents.Agents.Contains(agent), "the fake agent's turn to end");
        Assert.True(!app.Agents.Agents.Contains(agent) || !agent.IsFailed);
        await DargApp.Settle(300);
        Assert.Empty(Sandbox.Notifications);
    }

    [AvaloniaFact]
    public async Task Send_back_writes_the_notes_moves_the_card_and_starts_a_rework_agent()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "QA Ready", "The logo's edges are jagged." + HowToCheck);
        await app.Start();

        app.Project.Section = Section.Board;
        await app.Api("send-back", new { project = "proj", card = card.Id, notes = "still jagged at 150% zoom" });
        Assert.Equal(Section.Board, app.Project.Section);

        var after = app.Read(card.Id);
        Assert.Equal("In Progress", after.Status);
        var text = File.ReadAllText(Path.Combine(app.BoardFolder, "items", after.File));
        Assert.Contains("## QA notes", text);
        Assert.Contains("still jagged at 150% zoom", text);
        var agent = app.Agents.ForCard(card.Id);
        Assert.NotNull(agent);
        Assert.Equal(AgentPurposes.Rework, agent.Purpose);
        await app.Until(() => app.Prompts().Count > 0, "the rework agent to be sent its prompt");
        Assert.StartsWith("This card came back from QA.", app.Prompts()[0]);
        Assert.Contains("still jagged at 150% zoom", app.Prompts()[0]);
    }

    [AvaloniaFact]
    public async Task Send_back_refuses_a_card_still_in_progress()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "In Progress");
        await app.Start();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("send-back", new { project = "proj", card = card.Id, notes = "x" }));
        Assert.Contains("400", error.Message);
        Assert.Empty(app.Agents.Agents);
        Assert.Equal("In Progress", app.Read(card.Id).Status);
    }

    [AvaloniaFact]
    public async Task A_reworked_card_back_in_QA_gets_a_QA_agent_after_the_turn()
    {
        using var app = DargApp.Make();
        using var turns = app.HoldTurns();
        var card = app.Card("fix the logo aliasing", "QA Ready", "The logo's edges are jagged." + HowToCheck);
        await app.Start();
        await app.Api("send-back", new { project = "proj", card = card.Id, notes = "still jagged" });
        var rework = app.Agents.ForCard(card.Id)!;
        await app.Until(() => rework.State == AgentState.Working, "the rework agent to start working");

        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("QA Ready"));
        await DargApp.Settle(1000);
        Assert.DoesNotContain(app.Agents.Agents, a => a.Purpose == AgentPurposes.Qa);

        turns.Release();
        await app.Until(() => app.Agents.Agents.Any(a => a.CardId == card.Id && a.Purpose == AgentPurposes.Qa),
            "a QA agent on the card once the rework turn ended");
        Assert.DoesNotContain(rework, app.Agents.Agents);
        await app.Until(() => app.Prompts().Any(p => p.Contains("QA it for me")), "the QA agent to be sent its prompt");
    }

    [AvaloniaFact]
    public async Task A_card_reaching_QA_from_ordinary_work_gets_no_QA_agent()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.ForCard(card.Id)!;
        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("QA Ready"));
        await app.Until(() => agent.State == AgentState.Idle || !app.Agents.Agents.Contains(agent), "the agent's turn to end");
        await DargApp.Settle(1500);
        Assert.DoesNotContain(app.Agents.Agents, a => a.Purpose == AgentPurposes.Qa);
    }

    [AvaloniaFact]
    public async Task Improve_puts_the_agent_on_the_card_and_locks_it_until_its_turn_ends()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo", "To Do", "jagged");
        await app.Start();
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            await app.Api("improve-card", new { project = "proj", card = card.Id });
            var agent = Assert.Single(app.Agents.Agents);
            Assert.Equal(AgentPurposes.Improve, agent.Purpose);
            Assert.Equal(card.Id, agent.CardId);
            Assert.Same(agent, app.Agents.ForCard(card.Id));

            var tile = app.Board.Show(card.Id)!;
            Assert.True(tile.HasAgent);
            Assert.False(tile.CanStart);
            app.Board.Open(tile);
            Assert.False(app.Board.Editor!.CanWorkOn);

            await app.Api("improve-card", new { project = "proj", card = card.Id });
            Assert.Single(app.Agents.Agents);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }
}
