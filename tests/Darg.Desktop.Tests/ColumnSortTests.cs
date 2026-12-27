using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class ColumnSortTests
{
    static string Titles(ListViewModel list) => string.Join(" | ", list.Cards.Select(c => c.Card.Title));

    [AvaloniaFact]
    public async Task A_column_sorts_each_way_keeps_the_pick_and_refuses_a_drag_within_it()
    {
        using var app = DargApp.Make();
        var beta = app.Card("beta", "To Do");
        var alpha = app.Card("alpha", "To Do");
        var gamma = app.Card("gamma", "To Do");
        BoardStore.MarkMoved(DiskFileStore.Instance, app.BoardFolder, gamma, new DateTime(2026, 11, 1, 9, 0, 0));
        BoardStore.MarkMoved(DiskFileStore.Instance, app.BoardFolder, beta, new DateTime(2026, 11, 5, 9, 0, 0));
        BoardStore.MarkMoved(DiskFileStore.Instance, app.BoardFolder, alpha, new DateTime(2026, 11, 9, 9, 0, 0));
        await app.Start();
        var list = app.Board.Lists.Single(l => l.Name == "To Do");
        Assert.Equal("beta | alpha | gamma", Titles(list));

        list.SortTitleCommand.Execute(null);
        Assert.Equal("alpha | beta | gamma", Titles(list));
        list.ReverseSortCommand.Execute(null);
        Assert.Equal("gamma | beta | alpha", Titles(list));
        list.SortLongestCommand.Execute(null);
        Assert.Equal("gamma | beta | alpha", Titles(list));
        list.ReverseSortCommand.Execute(null);
        Assert.Equal("alpha | beta | gamma", Titles(list));
        list.SortNewestCommand.Execute(null);
        Assert.Equal("gamma | alpha | beta", Titles(list));

        var kept = ColumnSorts.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home);
        Assert.Equal(new ColumnSort(SortBy.Newest), kept[list.Key]);
        app.Board.Reload();
        Assert.Equal("gamma | alpha | beta", Titles(list));

        var order = File.ReadAllText(Path.Combine(app.BoardFolder, "board.json"));
        app.Board.Drop([list.Cards[2]], list, list.Cards[0].Id);
        Assert.Equal(order, File.ReadAllText(Path.Combine(app.BoardFolder, "board.json")));
        Assert.Contains("sorted", app.Board.Status);

        var other = app.Board.Lists.Single(l => l.Name == "In Progress");
        var doing = app.Card("delta", "In Progress");
        app.Board.Reload();
        app.Board.Drop([other.Cards.Single(c => c.Id == doing.Id)], list, null);
        Assert.Contains("delta", Titles(list));

        list.SortManualCommand.Execute(null);
        Assert.Equal("beta | alpha | gamma | delta", Titles(list));
        Assert.False(ColumnSorts.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home).ContainsKey(list.Key));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Order_by_card_number_rewrites_the_list_and_keeps_it_over_a_view_sort()
    {
        using var app = DargApp.Make();
        app.Card("beta", "To Do");
        app.Card("alpha", "To Do");
        app.Card("gamma", "To Do");
        app.Card("delta", "In Progress");
        await app.Start();
        var list = app.Board.Lists.Single(l => l.Name == "To Do");
        var progress = app.Board.Lists.Single(l => l.Name == "In Progress");
        app.Board.Move([list.Cards[2]], list.Id, list.Cards[0].Id);
        Assert.Equal("gamma | beta | alpha", Titles(list));
        list.SortTitleCommand.Execute(null);

        list.SortByNumberCommand.Execute(null);

        Assert.Equal("beta | alpha | gamma", Titles(list));
        Assert.False(ColumnSorts.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home).ContainsKey(list.Key));
        app.Board.Reload();
        Assert.Equal("beta | alpha | gamma", Titles(list));
        Assert.Equal("delta", Titles(progress));
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Moving_a_card_restarts_its_time_in_the_column_whoever_moves_it()
    {
        using var app = DargApp.Make();
        var dragged = app.Card("dragged", "To Do");
        var edited = app.Card("edited by an agent", "To Do");
        BoardStore.MarkMoved(DiskFileStore.Instance, app.BoardFolder, dragged, new DateTime(2026, 1, 1));
        BoardStore.MarkMoved(DiskFileStore.Instance, app.BoardFolder, edited, new DateTime(2026, 1, 1));
        await app.Start();
        await app.Until(() => app.Board.Passes > 0, "the board's first read");
        var before = DateTime.Now.AddSeconds(-5);

        app.Board.Move(app.Board.Lists.Single(l => l.Name == "To Do").Cards.Single(c => c.Id == dragged.Id), app.ColumnId("In Progress"));
        Assert.True(app.Read(dragged.Id).Moved > before);

        var file = Path.Combine(app.BoardFolder, "items", edited.File);
        File.WriteAllText(file, File.ReadAllText(file).Replace("**Status:** To Do", "**Status:** In Progress"));
        app.Board.Reload();
        await app.Until(() => app.Read(edited.Id).Moved > before, "the agent's move to be stamped");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task The_moved_stamp_a_pass_writes_sets_off_no_second_pass()
    {
        using var app = DargApp.Make();
        var edited = app.Card("edited by an agent", "To Do");
        BoardStore.MarkMoved(DiskFileStore.Instance, app.BoardFolder, edited, new DateTime(2026, 1, 1));
        await app.Start();
        await app.Until(() => app.Board.Passes > 0, "the board's first read");
        for (var i = 0; i < 10; i++) await DargApp.Settle(100);
        var before = DateTime.Now.AddSeconds(-5);

        var file = Path.Combine(app.BoardFolder, "items", edited.File);
        File.WriteAllText(file, File.ReadAllText(file).Replace("**Status:** To Do", "**Status:** In Progress"));
        await app.Until(() => app.Read(edited.Id).Moved > before, "the agent's move stamped by the pass the watcher set off");
        await app.Until(() => app.Board.Lists.Single(l => l.Name == "In Progress").Cards.Any(c => c.Id == edited.Id), "the card shown moved");
        var passes = app.Board.Passes;
        for (var i = 0; i < 15; i++) await DargApp.Settle(100);
        Assert.Equal(passes, app.Board.Passes);
        Assert.Equal("", app.Crashes());
    }
}
