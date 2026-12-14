using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0492: an agent on an in-memory claude (<see cref="FakeAgentLauncher"/>), so what the board, queues and
/// reports do with an agent that reports its states needs no python and no process. The tests that play the real
/// stream-json protocol through tools/perf/fake_claude.py stay for the start paths themselves.</summary>
public class InMemoryAgentTests
{
    const string Init = """{"type":"system","subtype":"init","session_id":"mem-1","model":"haiku","cwd":"."}""";
    const string Done = """{"type":"result","subtype":"success","is_error":false,"result":"all done","total_cost_usd":0.01}""";

    [AvaloniaFact]
    public async Task A_card_agent_is_sent_its_card_and_finishes_its_turn_with_no_claude_process()
    {
        using var app = DargApp.Make();
        var card = app.Card("tidy the shed", "To Do", "Thin.");
        await app.Start();
        var starts = app.ClaudeCalls().Count(c => (string?)c["kind"] == "start");

        var fake = new FakeAgentLauncher
        {
            // a claude that answers the first message of its turn at once
            OnCreate = p => p.OnLine = (q, line) =>
            {
                if (!line.Contains("\"type\":\"user\"", StringComparison.Ordinal)) return;
                q.Say(Init);
                q.Say(Done);
            },
        };
        app.Main.AgentLauncher = fake;
        await app.Api("work-on", new { project = "proj", card = card.Id });

        await app.Until(() => fake.Made.Count == 1, "the card agent's claude to be made by the launcher");
        var process = fake.Made[0];
        Assert.Contains("--permission-prompt-tool", process.Launch.Args);
        await app.Until(() => process.Written.Any(w => w.Contains(card.Id)), "the agent to be sent its card");
        // its turn ended well, so a work agent is forgotten (the same as with the real protocol): nothing is left on the card
        await app.Until(() => !app.Agents.Agents.Any(a => a.CardId == card.Id), "the finished card agent to leave the list");
        Assert.Equal(starts, app.ClaudeCalls().Count(c => (string?)c["kind"] == "start")); // fake_claude.py was never started for it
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
