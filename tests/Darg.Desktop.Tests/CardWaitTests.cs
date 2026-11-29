using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0248: a card blocked by something that isn't a card. Set from the panel or the API it goes to the backlog
/// with its reason on its tile, Work on asks, the API refuses it and Work All leaves it out; cleared it stays in the backlog.
/// With no manual step: a Blocked line written into a card (as its agent is told to, when it can't start) sends the card
/// back to the backlog once its agent has stopped, and a wait whose date has come is cleared.</summary>
public class CardWaitTests
{
    static CardViewModel Tile(DargApp app, string id) => app.Board.Lists.SelectMany(l => l.Cards).Single(c => c.Id == id);

    /// <summary>Write Blocked lines into a card file, after Labels, as a card agent is told to.</summary>
    static void WriteBlocked(DargApp app, Card card, string reason, string? until = null)
    {
        var file = Path.Combine(app.BoardFolder, "items", card.File);
        var text = File.ReadAllText(file).Replace("\r\n", "\n");
        var end = text.IndexOf('\n', text.IndexOf("- **Labels:**", StringComparison.Ordinal));
        File.WriteAllText(file, text.Insert(end, $"\n- **Blocked:** {reason}" + (until is null ? "" : $"\n- **Blocked until:** {until}")));
    }

    [AvaloniaFact]
    public async Task Blocked_through_the_API_it_goes_to_the_backlog_shows_why_and_nothing_starts_it_until_cleared()
    {
        Environment.SetEnvironmentVariable("FAKE_SECONDS", "30");
        try
        {
            using var app = DargApp.Make();
            var stalls = app.Card("check a week of stalls", "In Progress");
            var free = app.Card("free to start", "In Progress");
            await app.Start();
            await app.Api("show", new { project = "proj", section = "Board" });
            await DargApp.Settle(300);

            var reply = await app.Api("block", new { project = "proj", card = stalls.Id, reason = "waits on a published build holding 4e76e82", until = "installed 4e76e82 + 7 days" });
            Assert.Contains("\"blocked\": true", reply.Replace("\":true", "\": true"));
            Assert.Equal("Backlog", app.Read(stalls.Id).Status);
            await app.Until(() => app.Board.Lists.Single(l => l.Id == Board.Backlog).Cards.Any(c => c.Id == stalls.Id), "the card in the backlog list");
            var chip = Assert.Single(Tile(app, stalls.Id).BlockerChips);
            Assert.Equal("blocked: waits on a published build holding 4e76e82", chip.Chip);
            Assert.Equal(CardState.Blocked, Tile(app, stalls.Id).State);
            app.Shot("blocked-tile");

            // the card's JSON carries it
            var card = System.Text.Json.Nodes.JsonNode.Parse(await app.Api("card", new { project = "proj", id = stalls.Id }))!;
            Assert.Equal("waits on a published build holding 4e76e82", (string?)card["blockedReason"]);
            Assert.Equal("installed 4e76e82 + 7 days", (string?)card["blockedUntil"]);
            Assert.True((bool?)card["blocked"]);
            Assert.Empty(card["blockedBy"]!.AsArray());

            // Work on asks, the API refuses, Work All leaves it out
            Tile(app, stalls.Id).WorkOnCommand.Execute(null);
            await DargApp.Settle(100);
            Assert.Equal("Blocked: waits on a published build holding 4e76e82 (until installed 4e76e82 + 7 days). Start anyway?", Tile(app, stalls.Id).BlockedAsk);
            Tile(app, stalls.Id).CancelBlockedCommand.Execute(null);
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => app.Api("work-on", new { project = "proj", card = stalls.Id }));
            Assert.Contains("is marked blocked", refused.Message);
            var all = await app.Api("work-all", new { project = "proj" });
            Assert.Contains($"left out 1 blocked: {stalls.Id} (blocked: waits on a published build", all);
            await app.Until(() => app.Agents.Agents.Any(a => a.CardId == free.Id), "the free card's agent");
            Assert.DoesNotContain(app.Agents.Agents, a => a.CardId == stalls.Id);

            // cleared: it stays in the backlog, ready to pick up
            await app.Api("unblock", new { project = "proj", card = stalls.Id });
            Assert.Null(app.Read(stalls.Id).Blocked);
            Assert.Equal("Backlog", app.Read(stalls.Id).Status);
            await app.Until(() => !Tile(app, stalls.Id).HasBlockers, "the chip gone");
            await app.Api("work-on", new { project = "proj", card = stalls.Id });
            await app.Until(() => app.Agents.Agents.Any(a => a.CardId == stalls.Id), "an agent on the unblocked card");
        }
        finally { Environment.SetEnvironmentVariable("FAKE_SECONDS", "1"); }
    }

    [AvaloniaFact]
    public async Task The_panel_marks_a_card_blocked_and_clears_it()
    {
        using var app = DargApp.Make();
        var card = app.Card("waits on Sam", "To Do");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle(300);

        app.Board.Open(Tile(app, card.Id));
        var panel = app.Board.Editor!;
        Assert.True(panel.ShowMarkBlocked);
        Assert.False(panel.IsWaiting);
        panel.StartBlockCommand.Execute(null);
        Assert.False(panel.BlockCommand.CanExecute(null)); // no reason, no block
        panel.BlockReason = "waits on Sam's reply about the API";
        panel.BlockCommand.Execute(null);
        Assert.Null(app.Board.Editor);
        Assert.Equal("Backlog", app.Read(card.Id).Status);
        Assert.Equal("waits on Sam's reply about the API", app.Read(card.Id).Blocked);
        await app.Until(() => Tile(app, card.Id).HasBlockers, "the tile's chip");

        app.Board.Open(Tile(app, card.Id));
        panel = app.Board.Editor!;
        Assert.True(panel.IsWaiting);
        Assert.Equal("Blocked: waits on Sam's reply about the API", panel.WaitText);
        Assert.Contains("Nothing clears it by itself", panel.WaitEnds);
        Assert.False(panel.ShowMarkBlocked);
        Assert.DoesNotContain(panel.BlockedByLinks, l => l.Id == ""); // the reason has its banner, not a card link
        app.Shot("blocked-panel");
        panel.UnblockCommand.Execute(null);
        Assert.Null(app.Read(card.Id).Blocked);
        Assert.Equal("Backlog", app.Read(card.Id).Status);
    }

    [AvaloniaFact]
    public async Task A_card_its_agent_marked_blocked_goes_back_to_the_backlog_once_the_agent_stops_with_no_one_moving_it()
    {
        using var app = DargApp.Make();
        var card = app.Card("check a week of stalls", "To Do");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle(300);

        using var turns = app.HoldTurns();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Read(card.Id).Status == "In Progress" && app.Agents.ForCard(card.Id) is { Working: true }, "the agent at work");
        // the agent is told what to do when the card can't start yet
        await app.Until(() => app.Prompts().Any(p => p.Contains(card.Id)), "the card agent's prompt");
        Assert.Contains("- **Blocked:** <why, in a sentence>", app.Prompts().First(p => p.Contains(card.Id)));

        // it writes the lines; while its turn runs the card stays put
        WriteBlocked(app, card, "waits on a published build holding 4e76e82 being installed for 7 days", "installed 4e76e82 + 7 days");
        var passes = app.Board.Passes;
        await app.Until(() => app.Board.Passes > passes && app.Board.Sweeps > 0, "a read of the board after the write");
        await DargApp.Settle(300);
        Assert.Equal("In Progress", app.Read(card.Id).Status);

        // its turn ends: Darg returns the card to the backlog by itself
        turns.Release();
        await app.Until(() => app.Read(card.Id).Status == "Backlog", "the card back in the backlog");
        Assert.Equal("waits on a published build holding 4e76e82 being installed for 7 days", app.Read(card.Id).Blocked);
        await app.Until(() => app.Board.Lists.Single(l => l.Id == Board.Backlog).Cards.Any(c => c.Id == card.Id && c.HasBlockers), "its tile in the backlog with its chip");
        app.Shot("back-in-backlog");
    }

    [AvaloniaFact]
    public async Task A_blocked_card_found_outside_the_backlog_is_returned_and_one_whose_date_has_come_is_cleared()
    {
        using var app = DargApp.Make();
        var stray = app.Card("blocked but left in progress", "In Progress");
        var over = app.Card("its wait is over");
        WriteBlocked(app, stray, "waits on the release");
        WriteBlocked(app, over, "waits until the 1st", "2026-11-01");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        await app.Until(() => app.Read(stray.Id).Status == "Backlog", "the stray card back in the backlog");
        await app.Until(() => app.Read(over.Id).Blocked is null, "the ended wait cleared");
        Assert.Equal("Backlog", app.Read(over.Id).Status);
        Assert.Equal("waits on the release", app.Read(stray.Id).Blocked);
    }
}
