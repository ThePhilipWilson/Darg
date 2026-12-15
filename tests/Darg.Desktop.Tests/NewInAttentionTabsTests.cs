using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0264: a card moved into For Human Attention flags its board's tab and its project (the count on the project's
/// tab and the rail come from <see cref="BoardViewModel.NewAttention"/>) until the board is on screen, or the card leaves the column.</summary>
public class NewInAttentionTabsTests
{
    [AvaloniaFact]
    public async Task A_card_landing_in_attention_flags_its_board_and_project_until_the_board_is_viewed()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Side", DargApp.Columns, "S");
        var card = app.Card("Needs a call", "In Progress");
        var other = app.Card("Another call", "In Progress");
        await app.Start();
        var board = app.Board;
        app.Main.WindowActive = true;
        app.Project.OpenCommand.Execute(nameof(Section.Home)); // looking elsewhere
        await app.Until(() => board.BoardsRead, "the boards to be read");
        Assert.Equal(0, board.NewAttention);

        await app.Api("move-card", new { project = "proj", card = card.Id, column = BoardStore.AttentionName });
        await app.Until(() => board.Tabs.Single(t => t.Name == "Main").NewCount == 1, "the Main tab to count the new card");
        Assert.Equal(1, board.NewAttention);
        Assert.True(board.HasNewAttention);
        Assert.Equal(0, board.Tabs.Single(t => t.Name == "Side").NewCount);
        app.Shot("flagged");
        // what was seen is this machine's: kept in the instance folder, never the synced .darg
        var kept = NewInAttention.FileFor("proj", instanceFolder: app.Home);
        await app.Until(() => File.Exists(kept), $"{kept} to be written (in the background)");
        Assert.DoesNotContain(".darg", kept);

        // the window left and came back, still on Home: not seen
        app.Main.WindowActive = false;
        app.Main.WindowActive = true;
        Assert.Equal(1, board.NewAttention);

        // the Board section showing another board: Main's card still isn't seen
        board.Tabs.Single(t => t.Name == "Side").PickCommand.Execute(null);
        app.Project.OpenCommand.Execute(nameof(Section.Board));
        Assert.Equal(1, board.NewAttention);
        Assert.Equal(1, board.Tabs.Single(t => t.Name == "Main").NewCount);
        app.Shot("flagged-board");

        // Main on screen: seen
        board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        Assert.Equal(0, board.NewAttention);
        Assert.Equal(0, board.Tabs.Single(t => t.Name == "Main").NewCount);
        app.Shot("seen");

        // one dealt with before it was looked at (moved on, here sent to Done) stops being new too
        app.Project.OpenCommand.Execute(nameof(Section.Home));
        await app.Api("move-card", new { project = "proj", card = other.Id, column = BoardStore.AttentionName });
        await app.Until(() => board.NewAttention == 1, "the second card to be new");
        await app.Api("move-card", new { project = "proj", card = other.Id, column = "Done" });
        await app.Until(() => board.NewAttention == 0, "the card moved on to stop being new");
    }

    [AvaloniaFact]
    public async Task A_card_landing_while_its_board_is_on_screen_is_not_flagged()
    {
        using var app = DargApp.Make();
        var card = app.Card("Needs a call", "In Progress");
        await app.Start();
        var board = app.Board;
        app.Main.WindowActive = true;
        app.Project.OpenCommand.Execute(nameof(Section.Board));
        await app.Until(() => board.BoardsRead, "the boards to be read");

        var passes = board.Passes;
        await app.Api("move-card", new { project = "proj", card = card.Id, column = BoardStore.AttentionName });
        await app.Until(() => board.Passes > passes && board.CardInAttention(card.Id), "the board to read the move");
        Assert.Equal(0, board.NewAttention);
    }
}
