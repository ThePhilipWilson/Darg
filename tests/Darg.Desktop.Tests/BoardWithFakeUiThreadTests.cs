using Darg.Core.Platform.Adapters;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0493: the board view models take their UI thread in the constructor, so one runs with no MainWindow and no
/// Skia: a read lands on the board only when the test runs what the board posted.</summary>
public class BoardWithFakeUiThreadTests
{
    [AvaloniaFact]
    public async Task A_board_read_lands_through_the_UI_thread_it_was_given()
    {
        using var app = DargApp.Make();
        app.Be();
        var ui = new FakeUiThread();
        using var board = new BoardViewModel(ui, new ProjectConfig { Id = "proj", Name = "Proj", Boards = app.Boards }, DiskFileStore.Instance, app.Services);

        board.ReloadLater();
        for (var i = 0; i < 400 && ui.Pending == 0; i++) await Task.Delay(25);
        Assert.True(ui.Pending > 0, "the read posted its result to the UI thread it was given");
        Assert.Equal(0, board.Passes);

        ui.RunPending();
        Assert.Equal(1, board.Passes);
        Assert.True(board.BoardsRead);
    }
}
