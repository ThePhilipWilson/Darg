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
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        foreach (var c in cards) await app.Api("work-on", new { project = "proj", card = c.Id });
        var agents = cards.Select(c => app.Agents.Agents.Single(a => a.CardId == c.Id)).ToList();
        await app.Until(() => agents.All(a => a.State == AgentState.Working), "all ten agents to be at work");
        Dispatcher.UIThread.RunJobs(); // what their starts set off has run

        // WOR-0366: a board pass also lights the chips (BlockersLanded), and under load one started by a late watcher event (the
        // ten cards' moves) can land in the same RunJobs as the burst; it isn't the burst's, so each is counted apart
        var marks = app.Board.MarkNeedsRuns;
        var passes = app.Board.Passes;
        var disks = app.Agents.DiskChecks;
        foreach (var a in agents) a.State = AgentState.NeedsYou; // ten changes in one dispatcher turn
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(marks + 1 + (app.Board.Passes - passes), app.Board.MarkNeedsRuns);
        Assert.Equal(disks, app.Agents.DiskChecks);
        Assert.True(app.Board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the Main tab lit by the one pass");

        foreach (var a in agents) a.State = AgentState.Working;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(marks + 2 + (app.Board.Passes - passes), app.Board.MarkNeedsRuns);
        Assert.Equal(disks, app.Agents.DiskChecks);
        Assert.False(app.Board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the tab dark again");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }

    /// <summary>WOR-0366: what made the count one too many under load, played on purpose. A board pass landing while the
    /// burst is under way lights the chips once itself (BlockersLanded), and the burst's own pass is still one.</summary>
    [AvaloniaFact]
    public async Task A_board_pass_landing_in_a_burst_lights_the_chips_once_more_and_the_burst_once()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 3).Select(i => app.Card($"burst card {i}", "To Do")).ToList();
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();
        foreach (var c in cards) await app.Api("work-on", new { project = "proj", card = c.Id });
        var agents = cards.Select(c => app.Agents.Agents.Single(a => a.CardId == c.Id)).ToList();
        await app.Until(() => agents.All(a => a.State == AgentState.Working), "all three agents to be at work");
        Dispatcher.UIThread.RunJobs();

        var marks = app.Board.MarkNeedsRuns;
        var passes = app.Board.Passes;
        foreach (var a in agents) a.State = AgentState.NeedsYou; // the burst's pass is posted
        app.Board.ReloadLater(); // and a pass reads on the pool meanwhile, as one a late watcher event starts
        await app.Until(() => app.Board.Passes > passes, "the pass to land");
        Dispatcher.UIThread.RunJobs();

        Assert.True(app.Board.Passes > passes);
        Assert.Equal(marks + 1 + (app.Board.Passes - passes), app.Board.MarkNeedsRuns);
        Assert.True(app.Board.Tabs.Single(t => t.Name == "Main").NeedsYou, "the Main tab lit");
        turns.Release();
        Assert.Equal("", app.Crashes());
    }
}
