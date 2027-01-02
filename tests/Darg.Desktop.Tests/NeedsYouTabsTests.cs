using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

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

    // WOR-0631: the project tab's "!" pip and the Agents rail pip read Agents.NeedingYou. A Fettle chat lives in the shared
    // Mascot, not in the project's Agents list, so its question never lit them.
    [AvaloniaFact]
    public async Task The_project_pip_lights_while_a_Fettle_chat_of_that_project_is_asking()
    {
        using var app = DargApp.Make();
        await app.Start();
        var agents = app.Agents;
        Assert.False(agents.NeedingYou);

        var chat = app.Main.Mascot.PhoneSay("proj", null, "FAKE_ASK where should this go?", "FAKE_ASK where should this go?");
        await app.Until(() => chat.State == AgentState.NeedsYou, "Fettle to ask");
        await app.Until(() => agents.NeedingYou, "the project's pip to light for Fettle's question");

        await app.Api("fettle-answer", new { chat = chat.Id, answers = new Dictionary<string, string> { ["Which board?"] = "Main" } });
        await app.Until(() => !agents.NeedingYou, "the pip to go dark once Fettle is answered");
    }
}
