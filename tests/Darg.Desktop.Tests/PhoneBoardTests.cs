using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Mobile;
using Darg.Mobile.ViewModels;
using Darg.Mobile.Views;

namespace Darg.Desktop.Tests;

public class PhoneBoardTests
{
    [AvaloniaFact]
    public async Task A_backlog_is_triaged_from_the_phone()
    {
        using var app = DargApp.Make();
        var first = app.Card("Paint the splash screen", description: "Teal, with Fettle waving.");
        var second = app.Card("The export button crashes", type: "Bug");
        var third = app.Card("Tidy the docs index");
        var waiting = app.Card("Check the header", "QA Ready");
        BoardStore.SetBlockedBy(DiskFileStore.Instance, app.BoardFolder, third.Id, [first.Id]);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        using var client = Client();
        var shell = new ShellViewModel(Store(app, client.Connection), _ => client);
        var window = Phone(shell);
        var project = shell.OpenProjects();
        await DargApp.Wait(() => project.Projects.Count == 1, "the projects");
        shell.Show(new ProjectPageViewModel(project.Projects[0], shell));
        var page = Assert.IsType<ProjectPageViewModel>(shell.Page);
        var board = Assert.IsType<BoardSectionViewModel>(page.Board);
        Assert.False(page.ShowsBoard);
        Assert.Empty(board.Lists);
        page.PickCommand.Execute(page.Tabs.Single(t => t.Section.Name == "Board"));
        Assert.True(page.ShowsBoard);
        Assert.False(page.ShowsPlaceholder);
        await DargApp.Wait(() => board.Lists.Count > 0, "the board to load on the phone");

        Assert.Equal("Backlog", board.Current?.Name);
        Assert.Equal(new[] { "Backlog" }.Concat(DargApp.Columns).Append("Completed"), board.Lists.Select(l => l.Name));
        Assert.Equal([first.Id, second.Id, third.Id], board.Current!.Cards.Select(c => c.Id));
        Assert.True(board.Current.Cards[1].IsBug);
        Assert.Equal($"waits on {first.Id}", board.Current.Cards[2].Blockers);
        Assert.False(board.Current.Cards[0].HasBlockers);
        Assert.Equal("QA Ready 1", board.Lists.Single(l => l.Kind == "qa").Label);
        Shot(window, app, "1-backlog");

        await board.OpenCard(board.Current.Cards[0]);
        Assert.Equal($"{first.Id}: Paint the splash screen", board.Open?.Heading);
        Assert.Equal("Teal, with Fettle waving.", board.Open?.Body);
        Assert.Equal(first.Id, page.Showing.Card);
        Shot(window, app, "2-card");
        Assert.True(shell.Back());
        Assert.Null(board.Open);
        Assert.Null(page.Showing.Card);
        Assert.Same(page, shell.Page);

        var tile = board.Current.Cards.Single(c => c.Id == second.Id);
        board.StartMove(tile);
        Assert.True(board.SheetUp);
        Assert.DoesNotContain(board.MoveTargets, l => l.Name == "Backlog");
        Assert.False(page.FettleShows);
        await board.OpenCard(tile);
        Assert.Null(board.Open);
        Shot(window, app, "3-move-sheet");
        await board.MoveTo(board.MoveTargets.Single(l => l.Name == "In Progress"));
        Assert.False(board.SheetUp);
        Assert.True(page.FettleShows);
        Assert.Equal("In Progress", app.Read(second.Id).Status);
        Assert.Equal("Backlog", board.Current?.Name);
        Assert.Equal([first.Id, third.Id], board.Current!.Cards.Select(c => c.Id));
        Assert.Equal("In Progress 1", board.Lists.Single(l => l.Name == "In Progress").Label);
        await app.Until(() => app.Board.Lists.Single(l => l.Name == "In Progress").Cards.Select(c => c.Id).SequenceEqual([second.Id]), "the desktop board showing the move");
        Assert.Contains("Moved", board.Status);

        board.ListIndex = board.Lists.ToList().FindIndex(l => l.Name == "To Do");
        board.QuickTitle = "Sort the labels";
        Assert.True(board.QuickAddCommand.CanExecute(null));
        await board.QuickAdd();
        var added = BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder).Single(c => c.Title == "Sort the labels");
        Assert.Equal("To Do", added.Status);
        Assert.Equal([added.Id], board.Current!.Cards.Select(c => c.Id));
        Assert.Equal("", board.QuickTitle);
        Shot(window, app, "4-added");

        var strip = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "Strip");
        Assert.Equal(0, strip.Offset.X);
        board.ListIndex = board.Lists.Count - 1;
        await DargApp.Settle();
        Assert.True(strip.Offset.X > 0, "the strip didn't follow the swipe to Completed");
        Shot(window, app, "5-last-list");

        Assert.Equal("QA Ready", app.Read(waiting.Id).Status);
        window.Close();
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_move_the_desktop_refuses_says_why_and_the_phone_keeps_what_it_had()
    {
        using var app = DargApp.Make();
        var card = app.Card("Paint the splash screen");
        await app.Start();
        using var client = Client();
        var board = new BoardSectionViewModel((c, a) => client.Call(c, a), "proj");
        await board.Refresh();
        Assert.Equal([card.Id], board.Current!.Cards.Select(c => c.Id));

        BoardStore.Delete(DiskFileStore.Instance, app.BoardFolder, card.Id);
        board.StartMove(board.Current.Cards[0]);
        await board.MoveTo(board.MoveTargets.First(l => l.Name == "To Do"));
        Assert.True(board.Bad);
        Assert.Contains($"No card {card.Id}", board.Status);

        await board.Refresh();
        Assert.Empty(board.Current!.Cards);
        Assert.False(board.Bad);
    }

    [AvaloniaFact]
    public async Task A_tap_on_a_tile_opens_it_and_a_long_press_puts_up_its_move_sheet()
    {
        using var app = DargApp.Make();
        var card = app.Card("Paint the splash screen", description: "Teal.");
        await app.Start();
        using var client = Client();
        var shell = new ShellViewModel(Store(app, client.Connection), _ => client);
        var window = Phone(shell);
        var projects = shell.OpenProjects();
        await DargApp.Wait(() => projects.Projects.Count == 1, "the projects");
        shell.Show(new ProjectPageViewModel(projects.Projects[0], shell));
        var page = (ProjectPageViewModel)shell.Page!;
        page.PickCommand.Execute(page.Tabs.Single(t => t.Section.Name == "Board"));
        var board = page.Board!;
        await DargApp.Wait(() => board.Current?.Cards.Count == 1, "the backlog on the phone");
        await DargApp.Settle();
        Button Tile() => window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("tile") && b.IsEffectivelyVisible);

        var at = Centre(Tile());
        HeadlessWindowExtensions.MouseDown(window, at, Avalonia.Input.MouseButton.Left);
        HeadlessWindowExtensions.MouseUp(window, at, Avalonia.Input.MouseButton.Left);
        await DargApp.Wait(() => board.Open?.Body == "Teal.", "the tapped card to open");
        Assert.False(board.SheetUp);
        Assert.True(shell.Back());

        await DargApp.Settle(600);
        at = Centre(Tile());
        HeadlessWindowExtensions.MouseDown(window, at, Avalonia.Input.MouseButton.Left);
        await DargApp.Wait(() => board.SheetUp, "the long press to put up the move sheet", seconds: 5);
        HeadlessWindowExtensions.MouseUp(window, at, Avalonia.Input.MouseButton.Left);
        await DargApp.Settle(200);
        Assert.Equal(card.Id, board.Moving?.Id);
        Assert.Null(board.Open);
        Shot(window, app, "held");
        window.Close();
    }

    [AvaloniaFact]
    public async Task At_the_end_of_a_long_list_the_last_tiles_move_button_is_clear_of_Fettle()
    {
        using var app = DargApp.Make();
        for (var i = 1; i <= 15; i++) app.Card($"Backlog card {i}");
        await app.Start();
        var (window, _, page, board) = await OpenBoard(app);
        await DargApp.Wait(() => board.Current?.Cards.Count == 15, "the backlog on the phone");
        await DargApp.Settle();

        var list = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("tile") && b.IsEffectivelyVisible)
            .FindAncestorOfType<ScrollViewer>()!;
        list.Offset = new Vector(0, list.Extent.Height);
        await DargApp.Settle();
        Assert.True(list.Offset.Y > 0, "the list didn't scroll: too few cards to show the overlap");
        var move = list.GetVisualDescendants().OfType<Button>().Last(b => b.Classes.Contains("side"));
        var fab = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("fab") && b.IsEffectivelyVisible);
        Assert.True(page.FettleShows);
        var moveAt = Box(move, window);
        var fabAt = Box(fab, window);
        Shot(window, app, "long-list-end");
        Assert.False(moveAt.Intersects(fabAt), $"the last tile's ⇄ at {moveAt} is under the Fettle button at {fabAt}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_quick_add_box_stays_above_the_soft_keyboard()
    {
        using var app = DargApp.Make();
        app.Card("Paint the splash screen");
        await app.Start();
        var (window, view, _, board) = await OpenBoard(app);
        await DargApp.Wait(() => board.Current?.Cards.Count == 1, "the backlog on the phone");
        var safeArea = new Thickness(0, 24, 0, 16);
        view.Padding = safeArea;
        await DargApp.Settle();
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "QuickBox");
        var add = window.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Add card");
        var before = Box(box, window);
        Assert.True(before.Bottom > 700, $"the quick-add box starts at the foot of the phone, not at {before}");

        var keyboard = new Rect(0, 860 - 340, 412, 340);
        view.FitAbove(keyboard);
        await DargApp.Settle();
        Shot(window, app, "keyboard");
        var up = Box(box, window);
        Assert.True(up.Bottom <= keyboard.Top, $"the quick-add box at {up} is under the keyboard at {keyboard}");
        Assert.True(up.Bottom > keyboard.Top - 80, $"the quick-add box at {up} isn't just above the keyboard at {keyboard}");
        Assert.True(Box(add, window).Bottom <= keyboard.Top, "the Add button is under the keyboard");
        Assert.Equal(safeArea, view.Padding);

        view.FitAbove(default);
        await DargApp.Settle();
        Assert.Equal(before, Box(box, window));
        window.Close();
    }

    static Rect Box(Visual c, Visual to) => new(c.TranslatePoint(default, to)!.Value, c.Bounds.Size);

    static async Task<(Window, ShellView, ProjectPageViewModel, BoardSectionViewModel)> OpenBoard(DargApp app)
    {
        var client = Client();
        var shell = new ShellViewModel(Store(app, client.Connection), _ => client);
        var window = Phone(shell);
        var view = (ShellView)window.Content!;
        var projects = shell.OpenProjects();
        await DargApp.Wait(() => projects.Projects.Count == 1, "the projects");
        shell.Show(new ProjectPageViewModel(projects.Projects[0], shell));
        var page = (ProjectPageViewModel)shell.Page!;
        page.PickCommand.Execute(page.Tabs.Single(t => t.Section.Name == "Board"));
        return (window, view, page, page.Board!);
    }

    static Avalonia.Point Centre(Avalonia.Visual c) =>
        Avalonia.VisualExtensions.TranslatePoint(c, new Avalonia.Point(c.Bounds.Width / 2, c.Bounds.Height / 2), TopLevel.GetTopLevel(c)!)!.Value;

    [Fact]
    public void A_cards_body_is_its_description_and_sections_without_the_header_lines()
    {
        var text = "# T-0001: Paint it\r\n\r\n- **Status:** Backlog\r\n- **Labels:** art\r\n\r\n## Description\r\n\r\nTeal.\r\n\r\n## How to check\r\n\r\nLook.\r\n";
        Assert.Equal("Teal.\n\n## How to check\n\nLook.", PhoneCardDetail.BodyOf(text));
        Assert.Equal("(no description)", PhoneCardDetail.BodyOf("# T-0001: x\n\n- **Status:** Backlog\n\n## Description\n"));
    }

    static DargClient Client()
    {
        var parsed = Connection.ParseAddress(ArtifactHost.Server!.ApiUrl)!.Value;
        return new DargClient(new Connection(parsed.Address, parsed.Token!));
    }

    static ConnectionStore Store(DargApp app, Connection c)
    {
        var store = new ConnectionStore(Path.Combine(app.Folder, "phone", "connection.json"), Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        store.Save(c);
        return store;
    }

    static Window Phone(ShellViewModel shell)
    {
        var window = new Window { Width = 412, Height = 860, Content = new ShellView { DataContext = shell } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    static void Shot(Window window, DargApp app, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing was drawn.");
#pragma warning disable CS0618
        frame.Save(Path.Combine(app.Folder, "phone-board-" + name + ".png"));
#pragma warning restore CS0618
    }
}
