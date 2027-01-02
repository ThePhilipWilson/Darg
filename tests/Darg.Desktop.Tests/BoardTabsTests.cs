using Avalonia;
using Darg.Desktop.Views;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class BoardTabsTests
{
    static string Rows(BoardViewModel b) => string.Join(",", b.Rows.Select(r => r.SelectedBoard));
    static string Lit(BoardViewModel b) => string.Join(",", b.Tabs.Where(t => t.IsShown).Select(t => t.Name));

    [AvaloniaFact]
    public async Task A_tab_per_board_click_shows_one_ctrl_click_adds_and_removes()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Site", DargApp.Columns, "S");
        await app.Start();
        var board = app.Board;
        Assert.Equal(["Android", "Main", "Site"], board.Tabs.Select(t => t.Name));
        Assert.Equal("Android", Lit(board));

        board.Tabs.Single(t => t.Name == "Main").PickCommand.Execute(null);
        Assert.Equal("Main", Rows(board));
        Assert.Equal("Main", Lit(board));

        void CtrlClick(string name) { board.TabCtrl = true; board.Tabs.Single(t => t.Name == name).PickCommand.Execute(null); }
        CtrlClick("Site");
        CtrlClick("Android");
        Assert.Equal("Main,Android,Site", Rows(board));
        Assert.Equal("Android,Main,Site", Lit(board));

        CtrlClick("Android");
        Assert.Equal("Main,Site", Rows(board));
        CtrlClick("Main");
        Assert.Equal("Site", Rows(board));
        CtrlClick("Site");
        Assert.Equal("Site", Rows(board));

        CtrlClick("Main");
        board.Tabs.Single(t => t.Name == "Android").PickCommand.Execute(null);
        Assert.Equal("Android", Rows(board));
        Assert.Empty(ShownBoards.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home));
    }

    [AvaloniaFact]
    public async Task The_board_dropdown_is_gone_and_tabs_are_drawn()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        var tabs = app.Window.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is BoardTab).ToList();
        Assert.Equal(2, tabs.Count);
        Assert.DoesNotContain(app.Window.GetVisualDescendants().OfType<ComboBox>(), c => c.ItemsSource == app.Board.Boards);
        app.Shot("board-tabs");
    }

    static List<Button> RowTabs(DargApp app) => app.Window.GetVisualDescendants().OfType<Button>()
        .Where(b => b.DataContext is BoardTab && b.IsEffectivelyVisible && b.Bounds.Right > 0 && b.TranslatePoint(default, app.Window) is { X: >= 0 }).ToList();
    static Button? More(DargApp app) => app.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "MoreBoards" && b.IsVisible);

    [AvaloniaFact]
    public async Task Toolbar_row_shows_every_control_whole_the_filter_wide_enough_for_its_placeholder()
    {
        using var app = DargApp.Make();
        for (var i = 1; i <= 14; i++) BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, $"Story board number {i:00} with a long name", DargApp.Columns, "B" + i);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        foreach (var width in new[] { 1280, 1050 }) {
        app.Window.Width = width;
        await DargApp.Settle();
        app.Shot("board-toolbar-row-" + width);
        var more = More(app);
        var filter = app.Window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText?.StartsWith("Filter by ID") == true);
        var ft = new Avalonia.Media.FormattedText(filter.PlaceholderText!, System.Globalization.CultureInfo.InvariantCulture, Avalonia.Media.FlowDirection.LeftToRight,
            new Avalonia.Media.Typeface(filter.FontFamily, filter.FontStyle, filter.FontWeight), filter.FontSize, null);
        var f = filter.TranslatePoint(default, app.Window)!.Value;
        var inner = f.X + filter.Padding.Left + ft.Width + filter.Padding.Right;
        var fRight = f.X + filter.Bounds.Width;
        // WOR-0616: the filter is on a row of its own, under the board tabs
        Assert.True(f.Y >= more!.TranslatePoint(new Avalonia.Point(0, more!.Bounds.Height), app.Window)!.Value.Y - 0.5, $"at {width}: filter (y {f.Y}) sits under the board row");
        Assert.True(filter.Bounds.Width >= ft.Width + filter.Padding.Left + filter.Padding.Right + 2, $"at {width}: filter {filter.Bounds.Width} px, placeholder needs {ft.Width}");
        Assert.NotNull(more);
        var mr = more!.TranslatePoint(new Avalonia.Point(more.Bounds.Width, 0), app.Window)!.Value.X;
        Assert.True(mr <= app.Window.ClientSize.Width);
        Assert.True(fRight <= app.Window.ClientSize.Width);
        var row = new List<(string Name, Control C)>();
        foreach (var label in new[] { "+ Board", "Pick all", "+ Card" })
            row.Add((label, app.Window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == label && b.IsEffectivelyVisible)));
        row.Add(("Show completed", app.Window.GetVisualDescendants().OfType<CheckBox>().First(b => b.Content as string == "Show completed" && b.IsEffectivelyVisible)));
        row.Add(("more", more));
        row.Add(("filter", filter));
        // the filter row's controls (filter box, Show completed, + Card) never overlap each other; the board row is checked on its own
        var boardRow = new[] { "+ Board", "more" };
        var spans = row.Select(r => (r.Name, L: r.C.TranslatePoint(default, app.Window)!.Value.X, R: r.C.TranslatePoint(new Avalonia.Point(r.C.Bounds.Width, 0), app.Window)!.Value.X)).OrderBy(s => s.L).ToList();
        Assert.All(spans, s => Assert.True(s.R <= app.Window.ClientSize.Width + 0.5 && s.R - s.L > 0, $"at {width}: {s.Name} whole on screen"));
        var filterRow = spans.Where(s => !boardRow.Contains(s.Name)).ToList();
        for (var i = 1; i < filterRow.Count; i++)
            Assert.True(filterRow[i - 1].R <= filterRow[i].L + 0.5, $"at {width}: {filterRow[i - 1].Name} ends {filterRow[i - 1].R}, {filterRow[i].Name} starts {filterRow[i].L}");
        }
    }

    // WOR-0616: in a portrait window the filter box takes a row and its buttons wrap under it: nothing squeezed beside it
    [AvaloniaFact]
    public async Task Portrait_stacks_the_board_row_the_filter_box_and_its_buttons_vertically()
    {
        using var app = DargApp.Make();
        for (var i = 1; i <= 6; i++) BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, $"Story board {i}", DargApp.Columns, "B" + i);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Window.Width = 500; app.Window.Height = 1100;
        await DargApp.Settle();
        app.Shot("board-toolbar-portrait");
        var filter = app.Window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText?.StartsWith("Filter by ID") == true);
        var fp = filter.TranslatePoint(default, app.Window)!.Value;
        var completed = app.Window.GetVisualDescendants().OfType<CheckBox>().First(b => b.Content as string == "Show completed" && b.IsEffectivelyVisible);
        var card = app.Window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Card" && b.IsEffectivelyVisible);
        var newBoard = app.Window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Board" && b.IsEffectivelyVisible);
        var nb = newBoard.TranslatePoint(default, app.Window)!.Value;
        Assert.True(fp.Y > nb.Y + newBoard.Bounds.Height - 0.5, $"filter under the board row: filter {fp} {filter.Bounds}, + Board {nb} {newBoard.Bounds}, window {app.Window.ClientSize}");
        Assert.True(completed.TranslatePoint(default, app.Window)!.Value.Y >= fp.Y + filter.Bounds.Height - 0.5, "Show completed under the filter box, not beside it");
        Assert.True(card.TranslatePoint(new Avalonia.Point(card.Bounds.Width, 0), app.Window)!.Value.X <= app.Window.ClientSize.Width + 0.5, "+ Card whole on screen");
        Assert.True(filter.Bounds.Width >= ((Control)filter.Parent!).Bounds.Width - 1, $"filter box has the whole row ({filter.Bounds.Width} of {((Control)filter.Parent!).Bounds.Width})");
    }
    // WOR-0606: the "round avatar" in WOR-0604's screenshot was the picked board tab squeezed to a sliver ("M") beside the more pill,
    // not the Fettle mascot (a floating button at the window's bottom right, which never reaches the toolbar)
    [AvaloniaFact]
    public async Task Picked_tab_is_never_squeezed_to_a_round_sliver_beside_the_more_pill()
    {
        using var app = DargApp.Make();
        for (var i = 1; i <= 14; i++) BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, $"Story board number {i:00} with a long name", DargApp.Columns, "B" + i);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        foreach (var width in new[] { 1280, 1100, 1050, 1000 })
        {
            app.Window.Width = width;
            await DargApp.Settle();
            foreach (var picked in new[] { "Main", "Story board number 05 with a long name" })
            {
                app.Board.Tabs.Single(t => t.Name == picked).PickCommand.Execute(null);
                await DargApp.Settle();
                app.Shot($"board-picked-tab-{width}-{(picked == "Main" ? "short" : "long")}");
                var tab = RowTabs(app).Single(b => ((BoardTab)b.DataContext!).Name == picked);
                var more = More(app)!;
                var tl = tab.TranslatePoint(default, app.Window)!.Value.X;
                var tr = tl + tab.Bounds.Width;
                var ml = more.TranslatePoint(default, app.Window)!.Value.X;
                var rowOf = app.Window.GetVisualDescendants().OfType<OverflowRow>().Single(r => r.What == "boards");
                Assert.True(tab.Bounds.Width > tab.Bounds.Height * 1.5, $"at {width}: picked tab is {tab.Bounds.Width} x {tab.Bounds.Height}, round not a pill");
                Assert.True(tr <= ml + 0.5, $"at {width}: picked tab ends {tr}, the more pill starts {ml}");
                var text = tab.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == picked);
                var whole = new Avalonia.Media.FormattedText(picked, System.Globalization.CultureInfo.InvariantCulture, Avalonia.Media.FlowDirection.LeftToRight,
                    new Avalonia.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, null).Width;
                if (picked == "Main") Assert.True(text.Bounds.Width >= whole - 0.5, $"at {width}: a short name shows whole ({text.Bounds.Width} of {whole})");
                var fettle = app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MascotCritter");
                var fp = fettle.TranslatePoint(default, app.Window)!.Value;
                Assert.True(fp.X >= 0 && fp.X + fettle.Bounds.Width <= app.Window.ClientSize.Width && fp.Y >= 130, $"at {width}: Fettle is whole and below the toolbar");
            }
        }
    }

    [AvaloniaFact]
    public async Task Tabs_that_dont_fit_go_in_a_more_menu()
    {
        using var app = DargApp.Make();
        var names = Enumerable.Range(1, 13).Select(i => $"Story board number {i:00} with a long name").ToList();
        foreach (var n in names) BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, n, DargApp.Columns, "B" + n.Substring(20, 2));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Window.Width = 1500;
        await DargApp.Settle();
        var board = app.Board;
        Assert.Equal(14, board.Tabs.Count);

        var row = RowTabs(app);
        var more = More(app);
        Assert.NotNull(more);
        Assert.InRange(row.Count, 1, 13);
        Assert.Equal($"▾ {15 - row.Count} more", app.Window.GetVisualDescendants().OfType<OverflowRow>().Single(r => r.What == "boards").MoreText);
        var width = app.Window.ClientSize.Width;
        Assert.All(row.Append(more), b => Assert.True(b.TranslatePoint(new Avalonia.Point(b.Bounds.Width, 0), app.Window)!.Value.X <= width, "inside the window"));
        foreach (var name in new[] { "+ Card", "Show completed" })
        {
            var c = app.Window.GetVisualDescendants().OfType<Control>().First(x => x is ContentControl { Content: string t } && t == name && x.IsEffectivelyVisible);
            Assert.True(c.TranslatePoint(new Avalonia.Point(c.Bounds.Width, 0), app.Window)!.Value.X <= width, name + " on screen");
        }
        app.Shot("board-tabs-overflow");

        var tabsBox = app.Window.GetVisualDescendants().OfType<OverflowTabsPanel>().Single(p => p.Gap == 4);
        var tp = tabsBox.TranslatePoint(default, app.Window)!.Value;
        var mp = more.TranslatePoint(default, app.Window)!.Value;
        var tabBox = row[0].TranslatePoint(default, app.Window)!.Value;
        Assert.InRange(mp.Y + more.Bounds.Height / 2, tabBox.Y + row[0].Bounds.Height / 2 - 1, tabBox.Y + row[0].Bounds.Height / 2 + 1);
        Assert.InRange(mp.X, tp.X + tabsBox.Bounds.Width, tp.X + tabsBox.Bounds.Width + 40);
        var centre = more.TranslatePoint(new Avalonia.Point(more.Bounds.Width / 2, more.Bounds.Height / 2), app.Window)!.Value;
        Assert.Same(more, app.Window.GetVisualAt(centre) is { } hit ? hit.FindAncestorOfType<Button>() : null);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(app.Window, centre, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(app.Window, centre, Avalonia.Input.MouseButton.Left);
        await DargApp.Settle();
        Assert.True(more.Flyout!.IsOpen, "the list is open");
        Assert.Equal(15 - row.Count, ((MenuFlyout)more.Flyout).Items.Count);
        Assert.Equal("All", ((MenuItem)((MenuFlyout)more.Flyout).Items[0]!).Header);
        var popup = ((Avalonia.Controls.Primitives.PopupFlyoutBase)more.Flyout).Popup;
        var presenter = Assert.IsAssignableFrom<ItemsControl>(popup.Child);
        Assert.Equal(15 - row.Count, presenter.ItemCount);
        Assert.All(presenter.GetVisualDescendants().OfType<MenuItem>(), m => Assert.True(m.Bounds.Height > 0));
        Assert.Equal(15 - row.Count, presenter.GetVisualDescendants().OfType<MenuItem>().Count());
        app.Shot("board-tabs-overflow-open");
        more.Flyout.Hide();

        var hidden = board.Tabs.Where(t => !row.Any(b => b.DataContext == t)).ToList();
        Assert.Equal(14 - row.Count, hidden.Count);
        var pick = hidden.Last();
        var panel = app.Window.GetVisualDescendants().OfType<OverflowTabsPanel>().Single(p => p.Gap == 4);
        Assert.Equal(hidden.Select(t => t.Name), panel.Hidden.Select(t => t.Name));
        pick.PickCommand.Execute(null);
        await DargApp.Settle();
        Assert.Equal(pick.Name, Rows(board));
        Assert.Contains(RowTabs(app), b => b.DataContext == pick);
        Assert.DoesNotContain(panel.Hidden, t => t == pick);

        var other = RowTabs(app).Select(b => (BoardTab)b.DataContext!).First(t => t != pick);
        board.TabCtrl = true; other.PickCommand.Execute(null);
        await DargApp.Settle();
        Assert.Equal(2, board.Tabs.Count(t => t.IsShown));
        Assert.All(board.Tabs.Where(t => t.IsShown), t => Assert.Contains(RowTabs(app), b => b.DataContext == t));

        var before = RowTabs(app).Count;
        app.Window.Width = 1000; await DargApp.Settle();
        Assert.True(RowTabs(app).Count < before, "narrower: fewer in the row");
        Assert.Contains(RowTabs(app), b => ((BoardTab)b.DataContext!).IsShown);
        app.Window.Width = 5000; await DargApp.Settle();
        Assert.Null(More(app));
        Assert.Equal(14, RowTabs(app).Count);
    }

    [AvaloniaFact]
    public async Task Hidden_boards_new_attention_shows_on_the_more_button_and_menu()
    {
        using var app = DargApp.Make();
        var names = Enumerable.Range(1, 13).Select(i => $"Story board number {i:00} with a long name").ToList();
        foreach (var n in names) BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, n, DargApp.Columns, "B" + n.Substring(20, 2));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        app.Window.Width = 1500;
        await DargApp.Settle();
        var board = app.Board;
        var rowOf = app.Window.GetVisualDescendants().OfType<OverflowRow>().Single(r => r.What == "boards");
        var hiddenTab = rowOf.TabsPanel!.Hidden.Last();
        Assert.Equal(0, rowOf.MoreFresh);

        var folder = Directory.GetDirectories(app.Boards).Single(d => BoardStore.Load(DiskFileStore.Instance, d).Name == hiddenTab.Name);
        var card = BoardStore.Create(DiskFileStore.Instance, folder, "needs a call", "");
        await app.Api("move-card", new { project = "proj", card = card.Id, column = BoardStore.AttentionName });
        await app.Until(() => hiddenTab.NewCount == 1, "the hidden tab to count the new card");
        await DargApp.Settle();
        Assert.Equal(1, rowOf.MoreFresh);
        var more = More(app)!;
        Assert.Contains(more.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("freshpip"));
        app.Shot("more-pip");

        rowOf.More.Flyout!.ShowAt(more);
        await DargApp.Settle();
        var items = ((MenuFlyout)rowOf.More.Flyout!).Items.OfType<MenuItem>().ToList();
        var withPip = items.Where(m => m.Header is StackPanel sp && sp.Children.OfType<Border>().Any(b => b.Classes.Contains("freshpip"))).ToList();
        var one = Assert.Single(withPip);
        var sp1 = (StackPanel)one.Header!;
        Assert.Equal(hiddenTab.Name, sp1.Children.OfType<TextBlock>().First().Text);
        Assert.Equal("1", ((TextBlock)sp1.Children.OfType<Border>().Single().Child!).Text);
        app.Shot("more-pip-open");
        rowOf.More.Flyout!.Hide();
    }

    [AvaloniaFact]
    public async Task Few_boards_have_no_more_button()
    {
        using var app = DargApp.Make();
        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        Assert.Null(More(app));
        Assert.Equal(2, RowTabs(app).Count);
    }

    [AvaloniaFact]
    public async Task Tabs_drag_into_an_order_that_is_kept_and_sort_once()
    {
        using var app = DargApp.Make();
        var android = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Android", DargApp.Columns, "A");
        var site = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Site", DargApp.Columns, "S");
        Directory.SetCreationTimeUtc(site, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetCreationTimeUtc(app.BoardFolder, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetCreationTimeUtc(android, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle();
        var board = app.Board;
        string Names() => string.Join(",", board.Tabs.Select(t => t.Name));
        Assert.Equal("Android,Main,Site", Names());
        Assert.Equal("Android", Rows(board));

        Button Tab(string name) => RowTabs(app).Single(b => ((BoardTab)b.DataContext!).Name == name);
        var top = app.Window;
        Point Mid(Button b) => b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), top)!.Value;
        var from = Mid(Tab("Android"));
        var to = Mid(Tab("Site")) + new Point(Tab("Site").Bounds.Width / 2 - 2, 0);
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, from);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, from, Avalonia.Input.MouseButton.Left);
        for (var x = 1; x <= 4; x++)
            Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, from + (to - from) * (x / 4.0), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        app.Shot("board-tab-dragging");
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, to, Avalonia.Input.MouseButton.Left);
        await DargApp.Settle();
        Assert.Equal("Main,Site,Android", Names());
        Assert.Equal("Main,Site,Android", string.Join(",", board.Boards));
        Assert.Equal("Android", Rows(board));
        Assert.Equal(["Main", "Site", "Android"], BoardOrder.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home));
        app.Shot("board-tab-dragged");

        var main = Mid(Tab("Main"));
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, main, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, main, Avalonia.Input.MouseButton.Left);
        await DargApp.Settle();
        Assert.Equal("Main", Rows(board));

        board.ShowAllBoardsCommand.Execute(null);
        Assert.Equal("Main,Site,Android", Rows(board));

        BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Docs", DargApp.Columns, "D");
        await app.Until(() => board.Tabs.Count == 4, "the new board's tab");
        Assert.Equal("Main,Site,Android,Docs", Names());
        using (var again = new BoardViewModel(app.Main.Ui, app.Project.Config, app.Main.Files, app.Services))
            Assert.Equal("Main,Site,Android,Docs", string.Join(",", again.Tabs.Select(t => t.Name)));

        var docs = Path.Combine(app.Boards, "Docs");
        Directory.SetCreationTimeUtc(docs, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc));
        var byAge = top.GetVisualDescendants().OfType<Button>().Single(b => b.Command == board.SortBoardsByAgeCommand);
        Assert.True(byAge.IsEffectivelyVisible);
        byAge.Command!.Execute(null);
        Assert.Equal("Site,Main,Android,Docs", Names());
        Assert.Equal(["Site", "Main", "Android", "Docs"], BoardOrder.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home));
        board.SortBoardsByNameCommand.Execute(null);
        Assert.Equal("Android,Docs,Main,Site", Names());
        Assert.Equal(["Android", "Docs", "Main", "Site"], BoardOrder.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home));
        board.MoveBoard(3, 0);
        Assert.Equal("Site,Android,Docs,Main", Names());
        app.Shot("board-tabs-sorted");
    }

    [AvaloniaFact]
    public async Task Set_as_default_on_a_tab_makes_new_cards_land_there()
    {
        using var app = DargApp.Make();
        var art = BoardStore.CreateBoard(DiskFileStore.Instance, app.Boards, "Art", DargApp.Columns, "T");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board" });
        await DargApp.Settle();
        var board = app.Board;
        BoardTab Tab(string name) => board.Tabs.Single(t => t.Name == name);

        Assert.True(Tab("Main").IsDefault);
        Assert.False(Tab("Art").IsDefault);
        Assert.Equal(app.BoardFolder, board.InboxFolder);

        var artTab = RowTabs(app).Single(b => b.DataContext == Tab("Art"));
        var at = artTab.TranslatePoint(new Point(artTab.Bounds.Width / 2, artTab.Bounds.Height / 2), app.Window)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(app.Window, at, Avalonia.Input.MouseButton.Right);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(app.Window, at, Avalonia.Input.MouseButton.Right);
        await DargApp.Settle();
        var menu = artTab.ContextMenu!;
        Assert.True(menu.IsOpen, "the tab's menu is open");
        var item = menu.GetLogicalDescendants().OfType<MenuItem>().Single(m => (string?)m.Header == "Set as default");
        Assert.False(((TextBlock)item.Icon!).IsVisible);
        app.Shot("board-tab-menu");
        item.Command!.Execute(null);
        menu.Close();
        await DargApp.Settle();
        Assert.True(Tab("Art").IsDefault);
        Assert.False(Tab("Main").IsDefault);
        Assert.Equal("Art", DefaultBoard.Load(DiskFileStore.Instance, "proj", instanceFolder: app.Home));
        Assert.Equal(art, board.InboxFolder);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(app.Window, at, Avalonia.Input.MouseButton.Right);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(app.Window, at, Avalonia.Input.MouseButton.Right);
        await DargApp.Settle();
        Assert.True(menu.IsOpen);
        Assert.True(((TextBlock)item.Icon!).IsVisible);
        app.Shot("board-tab-menu-default");
        menu.Close();
        await DargApp.Settle();

        var reply = JsonNode.Parse(await app.Api("new-card", new { project = "proj", title = "Paint the splash screen", description = NewCardTests.Description }))!.AsObject();
        Assert.Equal("Art", (string?)reply["board"]);
        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, art), c => c.Title == "Paint the splash screen");
        await app.Until(() => app.ClaudeCalls().Any(c => (string?)c["kind"] == "ask" && ((string?)c["text"] ?? "").Contains("Board: Main")
            && ((string?)c["text"] ?? "").Contains("Paint the splash screen")), "Haiku asked from the default board, offering Main");
        var ask = app.ClaudeCalls().First(c => (string?)c["kind"] == "ask" && ((string?)c["text"] ?? "").Contains("Paint the splash screen"));
        Assert.Equal(Path.GetFullPath(Haiku.Folder()!).TrimEnd('\\', '/'), Path.GetFullPath((string)ask["cwd"]!).TrimEnd('\\', '/'), ignoreCase: true);

        var notes = app.Project.Notes!;
        notes.NewNoteCommand.Execute(null);
        notes.Editor!.Text = "the logo is blurry on the start screen";
        notes.Editor.MakeTicketCommand.Execute(null);
        await DargApp.Settle();
        Assert.Contains(BoardStore.ReadCards(DiskFileStore.Instance, art), c => c.Title.Contains("the logo is blurry"));
        Assert.DoesNotContain(BoardStore.ReadCards(DiskFileStore.Instance, app.BoardFolder), c => c.Title.Contains("the logo is blurry"));

        using (var again = new BoardViewModel(app.Main.Ui, app.Project.Config, app.Main.Files, app.Services))
        {
            Assert.True(again.Tabs.Single(t => t.Name == "Art").IsDefault);
            Assert.Equal(art, again.InboxFolder);
        }

        DefaultBoard.Save(DiskFileStore.Instance, "proj", "Artwork", instanceFolder: app.Home);
        using (var renamed = new BoardViewModel(app.Main.Ui, app.Project.Config, app.Main.Files, app.Services))
        {
            Assert.Equal(app.BoardFolder, renamed.InboxFolder);
            Assert.True(renamed.Tabs.Single(t => t.Name == "Main").IsDefault);
        }
    }
}
