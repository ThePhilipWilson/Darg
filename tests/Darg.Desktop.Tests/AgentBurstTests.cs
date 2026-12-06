using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0322: what an agent's state change sets off on the board and the agents list runs once for a burst of
/// changes, and reads no free space on the UI thread.</summary>
public class AgentBurstTests
{
    [AvaloniaFact]
    public async Task Ten_agents_changing_state_together_light_the_chips_once_and_read_no_disk()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 10).Select(i => app.Card($"burst card {i}", "To Do")).ToList();
        await app.Start();
        using var turns = app.HoldTurns();
        foreach (var c in cards) await app.Api("work-on", new { project = "proj", card = c.Id });
        var agents = cards.Select(c => app.Agents.Agents.Single(a => a.CardId == c.Id)).ToList();
        await app.Until(() => agents.All(a => a.State == AgentState.Working), "all ten agents to be at work");
        Dispatcher.UIThread.RunJobs(); // what their starts set off has run

        var marks = app.Board.MarkNeedsRuns;
        var disks = app.Agents.DiskChecks;
        foreach (var a in agents) a.State = AgentState.NeedsYou; // ten changes in one dispatcher turn
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(marks + 1, app.Board.MarkNeedsRuns);
        Assert.Equal(disks, app.Agents.DiskChecks);
        Assert.True(app.Board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the Main tab lit by the one pass");

        foreach (var a in agents) a.State = AgentState.Working;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(marks + 2, app.Board.MarkNeedsRuns);
        Assert.Equal(disks, app.Agents.DiskChecks);
        Assert.False(app.Board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the tab dark again");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }
}
