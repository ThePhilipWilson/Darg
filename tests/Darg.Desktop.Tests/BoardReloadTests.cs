using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class BoardReloadTests
{
    static async Task<List<string>> Sections(Func<Task> body)
    {
        var seen = new List<string>();
        StallWatch.Shared.SectionEnded = p => { lock (seen) seen.Add(p); };
        try { await body(); }
        finally { StallWatch.Shared.SectionEnded = null; }
        lock (seen) return seen.ToList();
    }

    static bool ReEntered(string path) =>
        path.IndexOf("Agents.RefreshCards >", StringComparison.Ordinal) is var at and >= 0 && path[at..].Contains("Board.Reload", StringComparison.Ordinal);

    const string HowToCheck = "\n\n## How to check\n\nOpen the board and look at the logo.\n";

    [AvaloniaFact]
    public async Task Several_QA_agents_finishing_together_never_reload_the_board_inside_RefreshCards()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 4).Select(i => app.Card($"check number {i}", "QA Ready", "Make the logo crisp." + HowToCheck)).ToList();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        var seen = await Sections(async () =>
        {
            await app.Api("qa-all", new { project = "proj" });
            await app.Until(() => app.Agents.Agents.Count(a => a.Purpose == AgentPurposes.Qa) == 4, "the four QA agents to start");
            await app.Until(() => app.Agents.Agents.Count == 0, "the four QA agents to end their turns and be forgotten");
            await DargApp.Settle(500);
        });

        Assert.Contains(seen, p => p.EndsWith("Agents.RefreshCards", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, ReEntered);
        Assert.All(app.Board.Lists.SelectMany(l => l.Cards), t => Assert.Null(t.Agent));
        Assert.All(cards, c => Assert.Equal("QA Ready", app.Read(c.Id).Status));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Agents_ending_their_turns_at_once_never_reload_the_board_inside_RefreshCards()
    {
        using var app = DargApp.Make();
        var cards = Enumerable.Range(1, 4).Select(i => app.Card($"work item {i}", "To Do")).ToList();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        var seen = await Sections(async () =>
        {
            await app.Api("work-all", new { project = "proj" });
            await app.Until(() => app.Agents.Agents.Count == 4, "the four agents to start");
            await app.Until(() => app.Agents.Agents.Count == 0, "the four agents to end their turns and be forgotten");
            await DargApp.Settle(500);
        });

        Assert.DoesNotContain(seen, ReEntered);
        Assert.All(app.Board.Lists.SelectMany(l => l.Cards), t => Assert.Null(t.Agent));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_card_moved_on_disk_shows_after_the_pass_and_the_lookups_answer_from_it()
    {
        using var app = DargApp.Make();
        var card = app.Card("moved by someone else", "To Do");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        var passes = app.Board.Passes;

        BoardStore.Move(DiskFileStore.Instance, app.BoardFolder, card.Id, app.ColumnId("Done"));

        await app.Until(() => app.Board.Lists.Single(l => l.Id == app.ColumnId("Done")).Cards.Any(c => c.Id == card.Id), "the move to show on the board");
        Assert.True(app.Board.Passes > passes);
        Assert.Contains(card.Id, app.Board.DoneCardIds());
        Assert.Equal("Main", app.Board.CardBoards()[card.Id]);
        Assert.Equal("", app.Crashes());
    }
}
