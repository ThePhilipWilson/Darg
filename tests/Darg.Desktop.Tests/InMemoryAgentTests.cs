using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class InMemoryAgentTests
{

    [AvaloniaFact]
    public async Task A_card_agent_is_sent_its_card_and_finishes_its_turn_with_no_claude_process()
    {
        using var app = DargApp.Make();
        var card = app.Card("tidy the shed", "To Do", "Thin.");
        await app.Start();
        var starts = app.ClaudeCalls().Count(c => (string?)c["kind"] == "start");

        var claude = new MemoryClaude(app);
        await app.Api("work-on", new { project = "proj", card = card.Id });

        await app.Until(() => claude.Starts == 1, "the card agent's claude to be made by the launcher");
        var process = claude.Agents[0];
        Assert.Contains("--permission-prompt-tool", process.Launch.Args);
        await app.Until(() => process.Written.Any(w => w.Contains(card.Id)), "the agent to be sent its card");
        await app.Until(() => !app.Agents.Agents.Any(a => a.CardId == card.Id), "the finished card agent to leave the list");
        Assert.Equal(starts, app.ClaudeCalls().Count(c => (string?)c["kind"] == "start"));
    }

    [AvaloniaFact]
    public async Task A_claude_that_cannot_be_found_says_so_in_the_transcript_and_starts_nothing()
    {
        using var app = DargApp.Make();
        var card = app.Card("sweep the yard", "To Do", "Thin.");
        await app.Start();
        var fake = new FakeAgentLauncher { Claude = null };
        app.Main.AgentLauncher = fake;
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Agents.Agents.Any(a => a.CardId == card.Id && a.State is AgentState.Exited), "the agent to report it couldn't start");
        Assert.Empty(fake.Made);
    }
}
