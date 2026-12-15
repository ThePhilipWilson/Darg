using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0262: a board tab (and All) is lit while a card on that board has an agent that needs the person, and goes
/// dark once it is answered.</summary>
public class NeedsYouTabsTests
{
    [AvaloniaFact]
    public async Task A_tab_is_lit_while_a_card_on_its_board_has_an_agent_asking()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var card = app.Card("FAKE_ASK pick a board", "To Do");
        await app.Start();
        var board = app.Board;
        Assert.DoesNotContain(board.Tabs, t => t.NeedsYou);
        Assert.False(board.AnyNeedsYou);

        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.Agents.Single(a => a.CardId == card.Id);
        await app.Until(() => agent.State == AgentState.NeedsYou, "the card's agent to ask");
        await app.Until(() => board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the Main tab to light");
        Assert.False(board.Tabs.Single(t => t.Name == "Android").NeedsYou);
        Assert.True(board.AnyNeedsYou);

        await app.Api("answer", new { id = agent.Id, answers = new Dictionary<string, string> { ["Which board?"] = "Main" } });
        await app.Until(() => !board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the tab to go dark once answered");
        Assert.False(board.AnyNeedsYou);
    }
}
