using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class HomeAgentCountTests
{
    [AvaloniaFact]
    public async Task Home_agents_heading_counts_the_agents_running()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            using var app = DargApp.Make();
            var card = app.Card("being worked on", "In Progress");
            await app.Start();
            Assert.Equal("Agents", app.Project.Home.AgentsTitle);

            await app.Api("work-on", new { project = "proj", card = card.Id });
            await app.Until(() => app.Agents.ForCard(card.Id)?.Working == true, "the agent at work");
            var running = app.Agents.Agents.Count(a => a.Working);
            await app.Until(() => app.Project.Home.AgentsTitle.StartsWith($"Agents · {running} running"), "Home's heading counting it");
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }

    // WOR-0634: Home's Agents heading counted the project's Agents list only, so a Fettle chat waiting on a question was left out.
    [AvaloniaFact]
    public async Task Home_agents_heading_names_a_Fettle_chat_that_is_asking()
    {
        using var app = DargApp.Make();
        await app.Start();
        Assert.DoesNotContain("need", app.Project.Home.AgentsTitle);

        var chat = app.Main.Mascot.PhoneSay("proj", null, "FAKE_ASK where should this go?", "FAKE_ASK where should this go?");
        await app.Until(() => chat.State == AgentState.NeedsYou, "Fettle to ask");
        await app.Until(() => app.Project.Home.AgentsTitle.Contains("1 needs you"), "Home's heading naming Fettle's question");

        await app.Api("fettle-answer", new { chat = chat.Id, answers = new Dictionary<string, string> { ["Which board?"] = "Main" } });
        await app.Until(() => !app.Project.Home.AgentsTitle.Contains("need"), "the heading dropping it once answered");
    }
}