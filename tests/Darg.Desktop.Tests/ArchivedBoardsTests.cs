using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class ArchivedBoardsTests
{
    static string Tabs(BoardViewModel b) => string.Join(",", b.Tabs.Select(t => t.Name));

    [AvaloniaFact]
    public async Task A_finished_board_is_archived_from_its_tab_and_restored()
    {
        using var app = DargApp.Make();
        var art = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Art", DargApp.Columns, "ART");
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Site", DargApp.Columns, "SIT");
        var sky = BoardStore.Create(DiskFileStore.Instance, art, "paint the sky");
        var sea = BoardStore.Create(DiskFileStore.Instance, art, "paint the sea");
        BoardStore.MoveToDone(DiskFileStore.Instance, art, sky.Id);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        var board = app.Board;
        board.Tabs.Single(t => t.Name == "Art").PickCommand.Execute(null);
        BoardTab Art() => board.Tabs.Single(t => t.Name == "Art");
        await app.Until(() => Art().OpenCards == 1, "Art read with one card not done");

        Assert.False(Art().CanArchive);
        Assert.Equal("Archive board (1 card not done)", Art().ArchiveText);
        Art().ArchiveCommand.Execute(null);
        Assert.Equal("Art,Main,Site", Tabs(board));
        Assert.Contains("not done", board.Status);
        Assert.Empty(ArchivedBoards.Load("proj", DiskFileStore.Instance, instanceFolder: app.Home));
        Assert.False(board.HasArchived);

        BoardStore.MoveToDone(DiskFileStore.Instance, art, sea.Id);
        board.ReloadLater();
        await app.Until(() => Art().CanArchive, "Art read with every card done");
        Art().ArchiveCommand.Execute(null);
        Assert.Equal("Main,Site", Tabs(board));
        Assert.DoesNotContain("Art", board.Boards);
        Assert.NotEqual("Art", board.SelectedBoard);
        Assert.DoesNotContain("Art", board.OtherBoards);
        Assert.Equal(["Art"], ArchivedBoards.Load("proj", DiskFileStore.Instance, instanceFolder: app.Home));
        Assert.Equal(["Art"], board.Archived.Select(a => a.Name));
        Assert.Equal("2 cards", board.Archived[0].Detail);
        Assert.Equal("Archived (1)", board.ArchivedButtonText);
        Assert.True(Directory.Exists(art));
        await app.Until(() => app.Window.GetVisualDescendants().OfType<Button>()
            .Any(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Archived boards" && b.IsEffectivelyVisible), "the Archived button");
        app.Shot("archived-button");

        await app.Reopen();
        board = app.Board;
        Assert.Equal("Main,Site", Tabs(board));
        await app.Until(() => board.Archived.Count == 1, "the Archived list after a restart");

        board.Archived[0].RestoreCommand.Execute(null);
        Assert.Equal("Art,Main,Site", Tabs(board));
        Assert.Equal("Art", board.SelectedBoard);
        Assert.Empty(ArchivedBoards.Load("proj", DiskFileStore.Instance, instanceFolder: app.Home));
        Assert.Empty(board.Archived);
        Assert.False(board.HasArchived);
    }

    [AvaloniaFact]
    public async Task The_last_board_showing_is_never_archived()
    {
        using var app = DargApp.Make();
        foreach (var c in BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder)) BoardStore.MoveToDone(DiskFileStore.Instance, app.BoardFolder, c.Id);
        await app.Start();
        var board = app.Board;
        var main = board.Tabs.Single();
        await app.Until(() => main.CanArchive, "Main read with every card done");
        main.ArchiveCommand.Execute(null);
        Assert.Equal("Main", Tabs(board));
        Assert.Empty(ArchivedBoards.Load("proj", DiskFileStore.Instance, instanceFolder: app.Home));
        Assert.Contains("only board", board.Status);
    }
}
