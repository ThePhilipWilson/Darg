using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Agents;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class StartStagesTests
{
    [AvaloniaFact]
    public async Task A_saved_agent_loaded_from_disk_answers_the_agent_API_with_a_start_and_no_wait()
    {
        using var app = DargApp.Make();
        await app.Start();
        var claude = new MemoryClaude(app);
        using var hold = claude.Hold();
        var chat = app.Agents.Start("a saved chat", purpose: AgentPurposes.Chat);
        await app.Until(() => chat.Stages.Has(StartStages.Launched), "the chat to be launched");
        chat.Save();
        AgentStore.Flush();

        await app.Reopen();

        var loaded = Assert.Single(app.Agents.Agents, a => a.Id == chat.Id);
        var start = JsonNode.Parse(await app.Api("agent", new { project = "proj", id = loaded.Id }))!["start"]!;
        Assert.Null(start["waitReason"]);
        Assert.Contains("no wait", (string)start["text"]!);
        Assert.Contains("accepted", loaded.StartText);
    }

    [AvaloniaFact]
    public async Task The_agent_API_shows_stage_timings_with_the_wait_reason_for_a_held_start_and_none_for_a_free_one()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("max-agents", new { project = "proj", max = 1 });
        var claude = new MemoryClaude(app);
        using var hold = claude.Hold();
        var first = app.Agents.Start("one chat", purpose: AgentPurposes.Chat);
        var second = app.Agents.Start("another chat", purpose: AgentPurposes.Chat);
        await app.Until(() => first.Stages.Has(StartStages.Launched), "the first agent to be launched");

        var free = JsonNode.Parse(await app.Api("agent", new { project = "proj", id = first.Id }))!["start"]!;
        Assert.Null(free["waitReason"]);
        var names = free["stages"]!.AsArray().Select(n => (string)n!["stage"]!).ToList();
        Assert.Contains("accepted", names);
        Assert.Contains("launched", names);
        Assert.DoesNotContain("waiting on the cap", names);
        Assert.Contains("no wait", (string)free["text"]!);

        Assert.True(second.IsPending);
        var held = JsonNode.Parse(await app.Api("agent", new { project = "proj", id = second.Id }))!["start"]!;
        Assert.Contains("most at once is 1", (string)held["waitReason"]!);
        Assert.Contains("waiting on the cap", held["stages"]!.AsArray().Select(n => (string)n!["stage"]!));
        Assert.DoesNotContain("launched", held["stages"]!.AsArray().Select(n => (string)n!["stage"]!));

        second.StartNowCommand.Execute(null);
        await app.Until(() => second.Stages.Has(StartStages.Launched), "the held agent to be launched");
        var done = JsonNode.Parse(await app.Api("agent", new { project = "proj", id = second.Id }))!["start"]!;
        Assert.Contains("most at once is 1", (string)done["waitReason"]!);
        Assert.Contains("released", done["stages"]!.AsArray().Select(n => (string)n!["stage"]!));
    }
}
