using Darg.Core.Platform.Adapters;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class DoneCardTests
{
    static string QaReport(DargApp app, Card card)
    {
        var folder = app.Project.Reports!.Folder;
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{DateTime.Now.AddMinutes(-5):yyyyMMdd-HHmm}-{card.Id}-qa.md");
        File.WriteAllText(file, $"---\nstatus: qa\ncard: {card.Id}\ntitle: {card.Title}\nagent: 0000000000\ncommits: \nrepo: {app.Repo}\n" +
                                $"date: {DateTime.Now.AddMinutes(-5):yyyy-MM-dd HH:mm}\nread: false\n---\n\n## Changed\n\nThe logo.\n\n## Look at\n\nThe logo.\n\n## Checked\n\nBuilt it.\n");
        return file;
    }

    [AvaloniaFact]
    public async Task A_card_moved_to_done_gets_its_done_report_then_its_finished_agent_goes()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        var agent = app.Agents.Start("look at the card", app.Repo, cardId: card.Id, name: "look");
        await app.Until(() => agent.State == AgentState.Idle, "the agent's turn to end");
        var qa = QaReport(app, card);
        await DargApp.Settle(500);
        Assert.Contains(agent, app.Agents.Agents);

        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("Done"));

        await app.Until(() => !app.Agents.Agents.Contains(agent), "the agent on the done card to be forgotten");
        Assert.False(agent.Open);
        Assert.False(File.Exists(qa));
        var reports = ReportStore.List(app.Project.Reports!.Folder, DiskFileStore.Instance);
        Assert.Contains(reports, r => r.Card == card.Id && !r.Qa);
        Assert.Null(app.Board.AgentFor?.Invoke(card.Id));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task An_agent_at_work_when_its_card_reaches_done_is_left_to_finish_then_goes()
    {
        using var app = DargApp.Make();
        var card = app.Card("fix the logo aliasing", "To Do");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.ForCard(card.Id)!;
        await app.Until(() => agent.State == AgentState.Working, "the agent to start working");

        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("Done"));
        await DargApp.Settle(1000);
        Assert.Contains(agent, app.Agents.Agents);
        Assert.Equal(AgentState.Working, agent.State);

        turns.Release();
        await app.Until(() => !app.Agents.Agents.Contains(agent), "the agent to go once its turn ended");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_QA_agent_that_passes_its_card_to_done_goes_once_its_turn_ends()
    {
        using var app = DargApp.Make();
        var card = app.Card("check the logo", "QA Ready", "The logo.\n\n## How to check\n\nLook at the logo.\n");
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        await app.Api("qa-all", new { project = "proj" });
        var qa = app.Agents.Agents.Single(a => a.CardId == card.Id && a.Purpose == AgentPurposes.Qa);
        await app.Until(() => qa.State == AgentState.Working, "the QA agent to start working");

        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("Done"));
        await DargApp.Settle(1000);
        Assert.Contains(qa, app.Agents.Agents);

        turns.Release();
        await app.Until(() => !app.Agents.Agents.Contains(qa), "the QA agent to go once its turn ended");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Clear_finished_takes_an_agent_closed_after_its_turn_on_a_done_card()
    {
        using var app = DargApp.Make();
        var done = app.Card("finished long ago", "Done");
        await app.Start();
        var stranded = app.Agents.Start("look at the card", app.Repo, cardId: done.Id, name: "look");
        await app.Until(() => stranded.State == AgentState.Idle, "the turn to end");
        Assert.True(stranded.CloseSession("Darg"));
        Assert.Equal("Complete, pending removal", stranded.StateText);

        app.Agents.ClearFinishedCommand.Execute(null);

        Assert.DoesNotContain(stranded, app.Agents.Agents);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Clear_finished_takes_an_agent_whose_card_is_done_on_another_board()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Aaa", DargApp.Columns, "AAA");
        var done = app.Card("finished on Main", "Done");
        await app.Start();
        var stranded = app.Agents.Start("look at the card", app.Repo, cardId: done.Id, name: "look");
        app.Board.SelectedBoard = "Main";
        await app.Until(() => stranded.State == AgentState.Idle, "the turn to end");
        app.Board.SelectedBoard = "Aaa";
        await DargApp.Settle(300);
        Assert.Equal("Aaa", app.Board.SelectedBoard);
        Assert.False(app.Board.IsDone(done.Id), "premise: the shown board doesn't hold the done card");
        Assert.True(app.Board.DoneCardIds().Contains(done.Id), "premise: the card is done on the project's other board");
        Assert.True(stranded.CloseSession("Darg"));
        app.Agents.RefreshCards();

        Assert.Equal("Complete, pending removal", stranded.StateText);
        app.Agents.ClearFinishedCommand.Execute(null);

        Assert.DoesNotContain(stranded, app.Agents.Agents);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Clean_up_forgets_the_agents_left_on_done_cards()
    {
        using var app = DargApp.Make();
        var done = app.Card("finished long ago", "Done");
        var open = app.Card("still being worked on", "To Do");
        await app.Start();
        File.WriteAllText(Path.Combine(app.Project.Reports!.Folder, $"20261101-0900-{done.Id}-qa.md"),
            $"---\nstatus: qa\ncard: {done.Id}\ntitle: finished long ago\ndate: 2026-11-01 09:00\nread: true\n---\n\n## Changed\n\nThe thing.\n");
        var stranded = app.Agents.Start("look at the card", app.Repo, cardId: done.Id, name: "look");
        var other = app.Agents.Start("look at the card", app.Repo, cardId: open.Id, name: "look");
        await app.Until(() => stranded.State == AgentState.Idle && other.State == AgentState.Idle, "both turns to end");
        Assert.Equal("Done", app.Read(done.Id).Status);
        await DargApp.Settle(500);
        Assert.Contains(stranded, app.Agents.Agents);

        app.Project.Reports!.CleanUpCommand.Execute(null);

        Assert.DoesNotContain(stranded, app.Agents.Agents);
        Assert.Contains(other, app.Agents.Agents);
        Assert.Contains("1 agent on done cards forgotten", app.Project.Reports.Status);
        Assert.Contains("1 QA report archived, 1 done report written", app.Project.Reports.Status);
        await DargApp.Settle(1500);
        Assert.Contains("1 agent on done cards forgotten", app.Project.Reports.Status);
    }

    static List<AgentViewModel> FlowAgents(DargApp app, string card) =>
        app.Agents.Agents.Where(a => a.CardId == card && a.Purpose == AgentPurposes.Flow).ToList();

    [AvaloniaFact]
    public async Task A_flow_agent_on_a_card_already_done_is_forgotten_when_the_list_refreshes()
    {
        using var app = DargApp.Make();
        var done = app.Card("finished long ago", "Done");
        await app.Start();
        var other = app.Card("also finished", "Done");
        var plain = app.Agents.Start("look at the card", app.Repo, cardId: other.Id, name: "look");
        await app.Api("run-flow", new { project = "proj", card = done.Id, flow = app.Agents.Flows.First().Name });
        await app.Until(() => FlowAgents(app, done.Id).Count > 0 && app.Agents.Agents.All(a => a.State != AgentState.Working), "the flow and the plain turn to end");

        await app.Until(() => { app.Agents.RefreshCards(); return FlowAgents(app, done.Id).Count == 0; }, "the flow agents to be forgotten");
        Assert.Contains(plain, app.Agents.Agents);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_flow_agent_still_working_on_a_done_card_goes_once_its_turn_ends()
    {
        using var app = DargApp.Make();
        var done = app.Card("finished long ago", "Done");
        await app.Start();
        using var turns = app.HoldTurns();
        await app.Api("run-flow", new { project = "proj", card = done.Id, flow = app.Agents.Flows.First().Name });
        await app.Until(() => FlowAgents(app, done.Id).Any(a => a.State == AgentState.Working), "a flow stage to start working");

        app.Agents.RefreshCards();
        await DargApp.Settle(500);
        Assert.NotEmpty(FlowAgents(app, done.Id));

        turns.Release();
        await app.Until(() => { app.Agents.RefreshCards(); return FlowAgents(app, done.Id).Count == 0; }, "the flow agents to go once their turns ended");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_flow_agent_started_on_an_already_done_card_is_forgotten_without_another_refresh()
    {
        using var app = DargApp.Make();
        var done = app.Card("finished long ago", "Done");
        await app.Start();
        await app.Api("run-flow", new { project = "proj", card = done.Id, flow = app.Agents.Flows.First().Name });
        await app.Until(() => FlowAgents(app, done.Id).Count == 0 && app.Agents.Agents.All(a => a.State != AgentState.Working) && app.Agents.Agents.Any() == false, "the flow's agents to be forgotten");
        Assert.Equal("", app.Crashes());
    }
}