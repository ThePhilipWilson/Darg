using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0318: Work on N moved each card and read the whole board on the UI thread after each (eleven reads for ten
/// cards, 2.2 s frozen in the load test). Now every agent starts first, the cards move together off the UI thread, and the
/// boards are read once, in a pass off it.</summary>
public class WorkOnBatchTests
{
    static async Task<List<string>> Sections(Func<Task> body)
    {
        var seen = new List<string>();
        StallWatch.Shared.SectionEnded = p => { lock (seen) seen.Add(p); };
        try { await body(); }
        finally { StallWatch.Shared.SectionEnded = null; }
        lock (seen) return seen.ToList();
    }

    [AvaloniaFact]
    public async Task Work_on_several_cards_moves_them_off_the_UI_thread_and_reads_the_board_once()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 4).Select(i => app.Card($"batch item {i}", "To Do")).ToList();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await app.Until(() => app.Board.Passes > 0, "the board's first read");
        await DargApp.Settle(300);
        var passes = app.Board.Passes;

        string said = "";
        var seen = await Sections(async () =>
            said = await app.Api("work-on", new { project = "proj", cards = string.Join(" ", cards.Select(c => c.Id)) }));
        var read = app.Board.Passes - passes;

        Assert.Contains("Started 4 agents", said);
        // every card had moved, and the board on screen had read it, by the time work-on answered
        var inProgress = app.ColumnId("In Progress");
        Assert.All(cards, c => Assert.Equal("In Progress", app.Read(c.Id).Status));
        Assert.All(cards, c => Assert.Contains(app.Board.Lists.Single(l => l.Id == inProgress).Cards, t => t.Id == c.Id));
        // no read of the board on the UI thread (the person's-click reload), and no move there
        Assert.DoesNotContain(seen, p => p.Contains("Board.Reload (click)", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, p => p.Contains("BoardStore.Move", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, p => p.Contains("BoardStore.Load", StringComparison.Ordinal));
        // a few passes for the batch's moves, not one per card on the UI thread (the Section checks above catch that): passes
        // coalesce, so how many the moves' watcher events and the agents starting make depends on timing; a loaded machine
        // made three (WOR-0453), so the bound is the batch's moves, the start and one more
        Assert.InRange(read, 1, 3);
        Assert.Equal(4, app.Agents.Agents.Count(a => cards.Any(c => c.Id == a.CardId)));
        Assert.Equal("", app.Crashes());
    }

    /// <summary>An agent's start waits for its folders and MCP flags, made on the pool (WOR-0318), and still starts claude
    /// with them: the artifacts folder exists and the session was given --strict-mcp-config.</summary>
    [AvaloniaFact]
    public async Task An_agent_started_in_a_batch_gets_its_folders_and_MCP_flags_made_off_the_UI_thread()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 3).Select(i => app.Card($"folder item {i}", "To Do")).ToList();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        await app.Api("work-on", new { project = "proj", cards = string.Join(" ", cards.Select(c => c.Id)) });
        await app.Until(() => app.ClaudeCalls().Count(c => (string?)c["kind"] == "start") >= 3, "the three agents' claude to start");

        foreach (var call in app.ClaudeCalls().Where(c => (string?)c["kind"] == "start"))
        {
            var args = call["args"]!.AsArray().Select(a => (string)a!).ToList();
            Assert.Contains("--strict-mcp-config", args);
            var at = args.IndexOf("--add-dir");
            Assert.True(at >= 0 && Directory.Exists(args[at + 1]), "the artifacts folder it was given exists: " + string.Join(" ", args));
        }
        Assert.Equal("", app.Crashes());
    }

    /// <summary>A batch's new tiles come in a few a frame (WOR-0318: ten laid out in one frame held the window ~400 ms), and
    /// every one is in its list by the time work-on answers.</summary>
    [AvaloniaFact]
    public async Task A_batchs_new_tiles_arrive_over_several_frames_and_all_land()
    {
        var was = Darg.Desktop.ViewModels.BoardViewModel.SpreadPerFrame;
        Darg.Desktop.ViewModels.BoardViewModel.SpreadPerFrame = 1;
        try
        {
            using var app = DargApp.Make();
            var cards = Enumerable.Range(1, 4).Select(i => app.Card($"spread item {i}", "To Do")).ToList();
            await app.Start();
            await app.Api("show", new { project = "proj", section = "Board" });
            await app.Until(() => app.Board.Passes > 0, "the board's first read");
            await DargApp.Settle(300);

            var seen = await Sections(() => app.Api("work-on", new { project = "proj", cards = string.Join(" ", cards.Select(c => c.Id)) }));

            // one new tile a frame: the pass's own frame, then a redraw from memory for each of the rest
            Assert.True(seen.Count(p => p.EndsWith("Board.Spread", StringComparison.Ordinal)) >= 3,
                "spread frames: " + string.Join(" | ", seen.Where(p => p.Contains("Spread"))));
            var inProgress = app.Board.Lists.Single(l => l.Id == app.ColumnId("In Progress"));
            Assert.All(cards, c => Assert.Contains(inProgress.Cards, t => t.Id == c.Id));
            Assert.All(app.Board.Lists.SelectMany(l => l.Cards), t => Assert.Equal(1, app.Board.Lists.SelectMany(l => l.Cards).Count(o => o.Id == t.Id)));
            Assert.Equal("", app.Crashes());
        }
        finally { Darg.Desktop.ViewModels.BoardViewModel.SpreadPerFrame = was; }
    }
}
