using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0460: a card left on the default board (Main) rates below green, and starting it from there first puts it
/// on the board of its story.</summary>
public class InboxStartTests
{
    const string Full = "When the board opens it should remember which columns were folded last time, so I don't have to fold " +
                        "the same ones again after every restart of the app.\n\n**Where:** the Board section.\n\n" +
                        "**Done when:**\n- a folded column is still folded after a restart\n";

    [AvaloniaFact]
    public async Task A_well_written_tagged_card_on_Main_is_not_green_and_starting_it_moves_it_to_its_story_board()
    {
        using var app = DargApp.Make();
        var guess = new FakeStoryGuess("Android");
        app.Services = app.Services with { StoryGuess = guess };
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var card = app.Card("remember folded columns", description: Full);
        var other = BoardStore.Create(DiskFileStore.Instance, android, "same card, on its own board", Full, ["board"]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        var tile = app.Board.Show(card.Id)!;
        Assert.False(tile.Quality.Green);
        Assert.Contains(TicketQuality.Placed, tile.Quality.Missing);
        Assert.True(app.Board.Show(other.Id)!.Quality.Green);

        tile = app.Board.Show(card.Id)!;
        await tile.Board.StartWork(tile);

        Assert.Contains(card.Id, guess.Asked);
        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, android), c => c.Id == card.Id);
        Assert.DoesNotContain(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), c => c.Id == card.Id);
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "an agent on the card, started after the move");
        Assert.True(app.Board.Show(card.Id)!.Quality.Green);
    }

    /// <summary>WOR-0477: the other ways in (Work All, a queue, the API's work-on) put the card on its story board first too.</summary>
    [AvaloniaFact]
    public async Task Work_All_puts_a_Main_card_on_its_story_board_before_starting_it()
    {
        using var app = DargApp.Make();
        var guess = new FakeStoryGuess("Android");
        app.Services = app.Services with { StoryGuess = guess };
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var card = app.Card("remember folded columns", "Backlog", description: Full);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        app.Board.Show(card.Id); // Main is the board showing
        Assert.Contains(card.Id, await app.Api("work-all", new { project = "proj" }));
        await app.Board.BatchesLanded();

        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, android), c => c.Id == card.Id);
        Assert.DoesNotContain(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), c => c.Id == card.Id);
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "an agent on the card, started after the move");
    }

    [AvaloniaFact]
    public async Task The_APIs_work_on_with_cards_puts_a_Main_card_on_its_story_board_before_starting_it()
    {
        using var app = DargApp.Make();
        var guess = new FakeStoryGuess("Android");
        app.Services = app.Services with { StoryGuess = guess };
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var card = app.Card("remember folded columns", "Backlog", description: Full);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        app.Board.Show(card.Id); // Main is the board showing
        await app.Api("work-on", new { project = "proj", cards = new[] { card.Id } });
        await app.Board.BatchesLanded();

        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, android), c => c.Id == card.Id);
        Assert.DoesNotContain(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), c => c.Id == card.Id);
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "an agent on the card, started after the move");
    }

    [AvaloniaFact]
    public async Task A_queue_puts_a_Main_card_on_its_story_board_before_starting_it()
    {
        using var app = DargApp.Make();
        var guess = new FakeStoryGuess("Android");
        app.Services = app.Services with { StoryGuess = guess };
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var card = app.Card("remember folded columns", "Backlog", description: Full);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        await app.Api("queue-new", new { project = "proj", name = "Plain", cards = new[] { card.Id }, flow = "none" });
        await app.Api("queue-run", new { project = "proj", queue = "Plain" });
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "an agent on the card, started after the move");

        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, android), c => c.Id == card.Id);
        Assert.DoesNotContain(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), c => c.Id == card.Id);
    }

    [AvaloniaFact]
    public async Task A_card_whose_story_is_not_plain_still_starts_where_it_is()
    {
        using var app = DargApp.Make();
        var guess = new FakeStoryGuess(null);
        app.Services = app.Services with { StoryGuess = guess };
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var card = app.Card("remember folded columns", description: Full);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });

        var tile = app.Board.Show(card.Id)!;
        await tile.Board.StartWork(tile);

        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), c => c.Id == card.Id);
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "an agent on the card, on Main");
    }

    /// <summary>Names the same story board for every card, remembering which cards it was asked about.</summary>
    sealed class FakeStoryGuess(string? board) : IStoryGuess
    {
        public List<string> Asked { get; } = [];
        public Task<string?> Suggest(Card card, IReadOnlyList<(string Name, IReadOnlyList<string> Titles)> stories)
        {
            lock (Asked) Asked.Add(card.Id);
            return Task.FromResult(board);
        }
    }
}