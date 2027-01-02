using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

public sealed class PortraitLayoutTests
{
    static IFileStore Disk => Darg.Core.Platform.Adapters.DiskFileStore.Instance;
    static Rect In(Control c, Control root) => new(c.TranslatePoint(default, root) ?? default, c.Bounds.Size);

    [AvaloniaFact]
    public async Task Every_section_fits_a_tall_window_with_nothing_clipped_or_overlapping()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        var problems = new List<string>();
        foreach (var section in new[] { "Home", "Board", "Notes", "Docs", "Design", "Agents", "Flows", "Reports", "Artifacts", "Mistakes", "Context", "Code", "GitHub", "Terminal" })
        {
            app.Project.OpenCommand.Execute(section);
            await DargApp.Settle(150);
            app.Shot("tall-" + section.ToLowerInvariant());
            var shown = window.GetVisualDescendants().OfType<Control>().Where(c => c.IsVisible && c.Bounds.Width > 0).ToList();
            foreach (var grid in shown.OfType<Grid>().Where(g => Portrait.GetReflow(g) && g is not null && g.GetVisualAncestors().All(a => a is not Control { IsVisible: false })))
            {
                var box = In(grid, window);
                if (grid.ColumnDefinitions.Count != 1) problems.Add($"{section}: {grid.Name ?? "a grid"} still has {grid.ColumnDefinitions.Count} columns");
                var kids = grid.Children.OfType<Control>().Where(c => c.IsVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0).Select(c => (c, r: In(c, window))).ToList();
                foreach (var (c, r) in kids)
                    if (r.Right > box.Right + 1 || r.Bottom > box.Bottom + 1 || r.X < box.X - 1) problems.Add($"{section}: {c.GetType().Name} {r} sticks out of {box}");
                var pane = kids.FirstOrDefault(k => Grid.GetColumn(k.c) == 0 && Grid.GetRow(k.c) < 2);
                foreach (var other in kids.Where(k => k.c != pane.c && pane.c is not null && Grid.GetRow(k.c) > Grid.GetRow(pane.c)))
                    if (other.r.Y < pane.r.Bottom - 1 && other.r.Height > 30) problems.Add($"{section}: {other.c.GetType().Name} {other.r} overlaps the pane {pane.r}");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [AvaloniaFact]
    public async Task A_window_taller_than_wide_stacks_the_pane_over_the_content_and_wide_puts_it_back()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Project.OpenCommand.Execute("Docs");
        await DargApp.Settle();
        var window = app.Window;
        var docs = window.GetVisualDescendants().OfType<DocsView>().First();
        var grid = docs.GetVisualDescendants().OfType<Grid>().First(g => Portrait.GetReflow(g));
        var pane = grid.Children.OfType<Border>().First();
        var content = grid.Children.OfType<Border>().Last();
        var project = window.GetVisualDescendants().OfType<ProjectView>().First(p => p.IsVisible);
        var rail = project.FindControl<StackPanel>("Rail")!;

        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        Assert.False(Portrait.GetIsPortrait(window));
        var wide = In(pane, window);
        Assert.Equal(Avalonia.Layout.Orientation.Vertical, rail.Orientation);
        Assert.True(wide.Right <= In(grid.Children.OfType<Control>().First(c => c != pane && c.IsVisible && Grid.GetColumn(c) == 1), window).X + 1);
        app.Shot("portrait-wide");

        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        await DargApp.Settle();
        var stackedPane = In(pane, window);
        var stackedBody = In(grid.Children.OfType<Control>().First(c => Grid.GetRow(c) == 1 && c.IsVisible && c != pane), window);
        Assert.Equal(Avalonia.Layout.Orientation.Horizontal, rail.Orientation);
        Assert.True(stackedPane.Bottom <= stackedBody.Y + 1, $"pane {stackedPane} above body {stackedBody}");
        Assert.True(stackedPane.Width > 800 && grid.ColumnDefinitions.Count == 1 && grid.RowDefinitions.Count == 3, $"the pane spans the width: {stackedPane}");
        Assert.True(stackedPane.Height > 100);
        Assert.True(In(rail, window).Bottom <= stackedPane.Y + 1, "the rail lies above the pane");
        app.Shot("portrait-tall");

        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        window.UpdateLayout();
        var pg = project.GetVisualDescendants().OfType<Grid>().First(g => Portrait.GetReflow(g));
        Assert.True(wide == In(pane, window), $"{wide} vs {In(pane, window)}; project grid cols {pg.ColumnDefinitions.Count} rows {pg.RowDefinitions.Count}; docs cols {grid.ColumnDefinitions.Count} rows {grid.RowDefinitions.Count}; "+string.Join(" | ", pg.Children.OfType<Control>().Select(c => $"{c.GetType().Name} c{Grid.GetColumn(c)} r{Grid.GetRow(c)} {c.Bounds}"))+" | grid "+pg.Bounds+" ports "+Portrait.GetIsPortrait(window));
        Assert.Equal(Avalonia.Layout.Orientation.Vertical, rail.Orientation);
    }

    /// <summary>WOR-0611: every rail button's icon and label sit on one line of alignment, each centred in its button, in both orientations; the Tests icon is its own glyph, not a second check mark beside Reports'.</summary>
    [AvaloniaFact]
    public async Task Every_rail_button_centres_its_icon_over_its_label_in_both_orientations()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        var project = window.GetVisualDescendants().OfType<ProjectView>().First(p => p.IsVisible);
        var rail = project.FindControl<StackPanel>("Rail")!;
        var problems = new List<string>();
        foreach (var (w, h, name) in new[] { (1400, 900, "wide"), (900, 1300, "tall") })
        {
            window.Width = w; window.Height = h;
            await DargApp.Settle(300);
            if (name == "tall") await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
            await DargApp.Settle(300);
            app.Shot("rail-" + name);
            var buttons = rail.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("rail") && b.IsVisible && b.Bounds.Width > 0).ToList();
            Assert.Contains(buttons, b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Tests"));
            var rows = buttons.Select(b =>
            {
                var tbs = b.GetVisualDescendants().OfType<TextBlock>().Where(t => t.FontSize is 17 or 15 or 9 && t.Text is { Length: > 0 } && t.Bounds.Width > 0 && t.Parent is StackPanel).ToList();
                var icon = tbs.First(t => t.FontSize > 9); var label = tbs.First(t => t.FontSize == 9);
                return (b, icon, label, box: In(b, window), i: In(icon, window), l: In(label, window));
            }).ToList();
            foreach (var r in rows)
            {
                var centre = r.box.X + r.box.Width / 2;
                if (Math.Abs(r.i.X + r.i.Width / 2 - centre) > 1.5) problems.Add($"{name}: {r.label.Text} icon centre {r.i.X + r.i.Width / 2:0.0} vs button {centre:0.0}");
                if (Math.Abs(r.l.X + r.l.Width / 2 - centre) > 1.5) problems.Add($"{name}: {r.label.Text} label centre {r.l.X + r.l.Width / 2:0.0} vs button {centre:0.0}");
                if (Math.Abs(r.i.Y - r.box.Y - (rows[0].i.Y - rows[0].box.Y)) > 1.5) problems.Add($"{name}: {r.label.Text} icon sits {r.i.Y - r.box.Y:0.0} down, {rows[0].label.Text}'s {rows[0].i.Y - rows[0].box.Y:0.0}");
                if (Math.Abs(r.l.Y - r.box.Y - (rows[0].l.Y - rows[0].box.Y)) > 1.5) problems.Add($"{name}: {r.label.Text} label sits {r.l.Y - r.box.Y:0.0} down, {rows[0].label.Text}'s {rows[0].l.Y - rows[0].box.Y:0.0}");
            }
            if (name == "tall") Assert.Single(rows.Select(r => Math.Round(r.box.Y)).Distinct());
            var glyphs = rows.Select(r => r.icon.Text).ToList();
            Assert.Equal(glyphs.Count, glyphs.Distinct().Count());
            Assert.DoesNotContain("✔", glyphs);
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Is_compact_for_a_tall_or_a_narrow_window_and_not_for_a_wide_one()
    {
        Assert.True(Portrait.Is(new Size(640, 480), false));
        Assert.True(Portrait.Is(new Size(900, 1300), false));
        Assert.False(Portrait.Is(new Size(1400, 900), true));
        Assert.False(Portrait.Is(new Size(700, 480), false));
        Assert.False(Portrait.Is(new Size(0, 0), true));
    }

    [AvaloniaFact]
    public async Task A_narrow_short_window_stacks_and_resizing_back_restores_the_wide_layout()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Project.OpenCommand.Execute("Docs");
        await DargApp.Settle();
        var window = app.Window;
        var docs = window.GetVisualDescendants().OfType<DocsView>().First();
        var grid = docs.GetVisualDescendants().OfType<Grid>().First(g => Portrait.GetReflow(g));
        var pane = grid.Children.OfType<Border>().First();

        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        Assert.False(Portrait.GetIsPortrait(window));
        var wide = In(pane, window);
        var columns = grid.ColumnDefinitions.Count;

        window.Width = 640; window.Height = 480;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "a 640x480 window to count as compact");
        Assert.Equal(1, grid.ColumnDefinitions.Count);

        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        window.UpdateLayout();
        Assert.Equal(columns, grid.ColumnDefinitions.Count);
        Assert.Equal(wide, In(pane, window));
    }

    [AvaloniaFact]
    public void Dragging_an_edge_across_the_square_point_flips_the_layout_once_each_way()
    {
        int Flips(IEnumerable<int> heights, bool start)
        {
            bool state = start; int flips = 0;
            foreach (var h in heights)
            {
                var next = Portrait.Is(new Size(1000, h), state);
                if (next != state) flips++;
                state = next;
            }
            return flips;
        }
        // wide -> tall, one pixel at a time, then back
        Assert.Equal(1, Flips(Enumerable.Range(800, 401), false));
        Assert.Equal(1, Flips(Enumerable.Range(800, 401).Reverse(), true));
        // wobbling inside the band changes nothing from either side
        var wobble = Enumerable.Range(0, 200).Select(i => 1000 + (i % 2 == 0 ? -20 : 20));
        Assert.Equal(0, Flips(wobble, false));
        Assert.Equal(0, Flips(wobble, true));
        // clearly past the band decides it
        Assert.True(Portrait.Is(new Size(1000, 1100), false));
        Assert.False(Portrait.Is(new Size(1000, 900), true));
        Assert.False(Portrait.Is(new Size(0, 500), true));
    }

    [AvaloniaFact]
    public async Task The_design_tree_page_and_planner_chat_stack_in_a_tall_window_and_sit_side_by_side_in_a_wide_one()
    {
        using var app = DargApp.Make();
        var design = Path.Combine(app.Docs, "design");
        Disk.CreateDirectory(design);
        Disk.WriteAllText(Path.Combine(design, "phone.md"), "---\nstatus: draft\nkind: feature\n---\n# Phone\n\nOn the phone.\n\n## Goals\n- Answer agents.\n");
        await app.Start();
        var window = app.Window;
        window.Width = 1600; window.Height = 900;
        await DargApp.Settle();
        app.Project.OpenCommand.Execute("Design");
        var d = app.Project.Design!;
        await app.Until(() => d.Tree.Count > 0, "the plan tree");
        d.SelectedNode = d.Tree[0];
        await app.Until(() => d.ShowChat && d.HasPage, "the page and the chat");
        await DargApp.Settle(200);
        var view = window.GetVisualDescendants().OfType<DesignView>().First(v => v.IsVisible);
        var grid = view.GetVisualDescendants().OfType<Grid>().First(g => Portrait.GetReflow(g));
        var tree = grid.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 0);
        var chat = grid.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 2);
        var wide = (tree: In(tree, window), chat: In(chat, window));
        Assert.True(wide.tree.Right <= wide.chat.X + 1 && wide.chat.Width <= 401);

        window.Width = 900; window.Height = 1300;
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        await DargApp.Settle(300);
        app.Shot("design-tall");
        var page = grid.Children.OfType<Control>().First(c => c.IsVisible && Grid.GetColumn(c) == 0 && c != tree && c != chat && Grid.GetColumnSpan(c) == 1);
        var t = In(tree, window); var p = In(page, window); var c2 = In(chat, window); var box = In(grid, window);
        Assert.Equal(1, grid.ColumnDefinitions.Count);
        Assert.True(t.Bottom <= p.Y + 1 && p.Bottom <= c2.Y + 1, $"tree {t}, page {p}, chat {c2} are stacked");
        Assert.True(t.Width > 800 && p.Width > 800 && c2.Width > 800, $"each spans the width: {t} {p} {c2}");
        Assert.True(p.Height > 100 && c2.Height > 100, $"nothing squeezed away: {p} {c2}");
        Assert.True(c2.Bottom <= box.Bottom + 1);

        window.Width = 1600; window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        Assert.Equal(wide, (In(tree, window), In(chat, window)));
    }

    /// <summary>The only horizontal scrollers allowed to hold more than their width in a portrait window, as (section, the type of the scroller's content). Empty: the board's list row wraps since WOR-0596. A section that needs one until its own card lands adds it here; an entry nothing uses fails the section test, so the list can only shrink.</summary>
    internal static readonly (string Section, string Content)[] AllowedSideScrollers = [];

    static List<string> SideScrollers(Control root, string where, ICollection<(string, string)>? used = null) =>
        root.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(s => s.IsVisible && s.Bounds.Width > 0 && s.GetVisualAncestors().All(a => a is not Control { IsVisible: false })
                        && s.HorizontalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                        && s.Extent.Width > s.Viewport.Width + 1)
            .Where(s => { var key = (where, s.Content?.GetType().Name ?? ""); if (!AllowedSideScrollers.Contains(key)) return true; used?.Add(key); return false; })
            .Select(s => $"{where}: a scroller {s.Bounds.Width:0} wide holds {s.Extent.Width:0} ({s.Parent?.GetType().Name}) h={s.HorizontalScrollBarVisibility} v={s.VerticalScrollBarVisibility} content={s.Content?.GetType().Name} {(s.Content as Control)?.DesiredSize} fits={Portrait.GetFitsWidth(s)} portrait={Portrait.GetIsPortrait(s)}").ToList();

    [AvaloniaFact]
    public async Task Agents_GitHub_and_Reports_have_nothing_wider_than_a_narrow_tall_window_and_the_wide_widths_stay()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        var wideCols = new Dictionary<string, double>();
        foreach (var section in new[] { "Agents", "GitHub", "Reports" })
        {
            app.Project.OpenCommand.Execute(section);
            await DargApp.Settle(200);
            var g = window.GetVisualDescendants().OfType<Grid>().First(x => Portrait.GetReflow(x) && x.IsVisible && x.Bounds.Width > 0
                && x.GetVisualAncestors().All(a => a is not Control { IsVisible: false }) && x.GetVisualAncestors().OfType<UserControl>().Any(u => u.GetType().Name.StartsWith(section)));
            wideCols[section] = g.Children.OfType<Control>().First(c => Grid.GetColumn(c) == 0).Bounds.Width;
        }
        Assert.Equal(480, wideCols["GitHub"], 1);
        Assert.Equal(480, wideCols["Reports"], 1);

        window.Width = 600; window.Height = 1000;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        var problems = new List<string>();
        foreach (var section in new[] { "Agents", "GitHub", "Reports" })
        {
            app.Project.OpenCommand.Execute(section);
            await DargApp.Settle(300);
            app.Shot("narrow-" + section.ToLowerInvariant());
            foreach (var c in window.GetVisualDescendants().OfType<Control>().Where(c => c.IsVisible && c.Bounds.Width > 0 && c.GetVisualAncestors().All(a => a is not Control { IsVisible: false } and not Viewbox)))
            {
                var r = In(c, window);
                if (r.Right > window.Bounds.Width + 1 && c is not ScrollViewer && c.GetVisualAncestors().OfType<ScrollViewer>().All(s => s.HorizontalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled))
                    problems.Add($"{section}: {c.GetType().Name} {r} is wider than the {window.Bounds.Width} window, inside {string.Join(" > ", c.GetVisualAncestors().OfType<Control>().Take(6).Select(a => a.GetType().Name + (a.Name is { } n ? "#" + n : "")))}");
            }
        }
        // the new-agent flyout holds to the window too
        app.Project.OpenCommand.Execute("Agents");
        await DargApp.Settle(200);
        window.Width = 300; window.Height = 1000;
        await DargApp.Settle(200);
        var view = window.GetVisualDescendants().OfType<AgentsView>().First(v => v.IsVisible);
        var button = view.FindControl<Button>("NewAgentButton")!;
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        await DargApp.Settle(200);
        var content = (Avalonia.Layout.Layoutable)flyout.Content!;
        var shownWidth = Math.Min(content.Width, content.MaxWidth);
        flyout.Hide();
        Assert.True(content.MaxWidth <= window.Bounds.Width - 24 + 0.5, $"the flyout is capped to the window, MaxWidth {content.MaxWidth}");
        Assert.True(shownWidth <= window.Bounds.Width,$"flyout content is {shownWidth} wide in a {window.Bounds.Width} window");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [AvaloniaFact]
    public async Task The_project_tabs_that_dont_fit_go_into_a_more_menu_and_the_selected_one_always_shows()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        for (int i = 0; i < 12; i++) app.Main.Projects.Add(app.Main.Projects[0]);
        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        await DargApp.Settle(300);
        var tabs = window.FindControl<ListBox>("ProjectTabs")!;
        var row = window.GetVisualDescendants().OfType<OverflowRow>().First(r => r.What == "projects");
        var panel = row.TabsPanel!;
        app.Shot("portrait-tabs");
        bool Showing(ListBoxItem i) => i.IsHitTestVisible && i.Bounds.Width > 0 && i.Bounds.X > -1000;
        List<ListBoxItem> Items() => tabs.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        var strip = In(row, window);
        var shown = Items().Where(Showing).ToList();
        Assert.True(shown.Count > 1 && shown.Count < Items().Count, $"some tabs show, some don't: {shown.Count} of {Items().Count}");
        Assert.All(shown, i => Assert.True(In(i, window).Right <= strip.Right + 1, $"{In(i, window)} sticks out of the tab strip {strip}"));
        Assert.Single(shown.Select(i => Math.Round(In(i, window).Y)).Distinct());
        // WOR-0613: two rows: the bar with its buttons, the tabs in a row of their own under it across the width
        var bar = In(window.FindControl<DockPanel>("TitleBarDock")!, window);
        Assert.True(bar.Bottom <= strip.Y + 1, $"the tabs sit under the bar: bar {bar}, tabs {strip}");
        Assert.True(strip.Width > window.Bounds.Width - 60, $"the tab row spans the window: {strip}");
        Assert.DoesNotContain(window.FindControl<DockPanel>("TitleBarDock")!.Children, c => c == row);
        Assert.True(row.More.IsVisible, "the more button shows");
        Assert.Equal(Items().Count - shown.Count, panel.HiddenEntries.Count);
        Assert.Empty(SideScrollers(window, "tabs"));

        // every project is reachable: each one the strip drops is a menu entry that selects it
        var last = app.Main.Projects.Count - 1;
        var hidden = panel.HiddenEntries.First();
        hidden.Pick();
        await DargApp.Settle(200);
        var picked = tabs.SelectedIndex;
        Assert.True(picked >= 0, "picking a menu entry selects that project");
        Assert.True(Showing(Items().First(i => i.IsSelected)), "the selected project shows in the strip");

        // the last project selected still shows, so a tab never hides the one on screen
        tabs.SelectedIndex = last;
        await DargApp.Settle(300);
        Assert.True(Showing(Items().First(i => i.IsSelected)), "the last project, once selected, shows in the strip");
        Assert.True(In(Items().First(i => i.IsSelected), window).Right <= strip.Right + 1);
        Assert.Empty(SideScrollers(window, "tabs"));

        // landscape keeps the single bar: the tabs sit inside it again
        window.Width = 1400; window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        var dock = window.FindControl<DockPanel>("TitleBarDock")!;
        Assert.Contains(dock.Children, c => c == row);
        Assert.False(window.FindControl<Panel>("TabStrip")!.IsVisible);
        Assert.True(In(row, window).Bottom <= In(dock, window).Bottom + 1, "landscape: the tabs are inside the 40px bar");
        app.Shot("landscape-tabs");
    }
    [AvaloniaFact]
    public async Task The_board_columns_wrap_in_a_tall_window_and_no_section_scrolls_sideways()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        var problems = new List<string>();
        var used = new HashSet<(string, string)>();
        foreach (var section in new[] { "Home", "Board", "Notes", "Docs", "Design", "Agents", "Flows", "Reports", "Artifacts", "Mistakes", "Context", "Code", "GitHub", "Terminal" })
        {
            app.Project.OpenCommand.Execute(section);
            if (section == "Context")
            {
                app.Project.Context.Selected = app.Project.Context.Items.First(i => i.Group == Darg.Core.Agents.ContextFiles.DargGroup);
                await DargApp.Settle(200);
            }
            await DargApp.Settle(200);
            problems.AddRange(SideScrollers(window, section, used));
            if (section == "Board")
            {
                var lists = window.GetVisualDescendants().OfType<Border>().Where(b => b.IsVisible && b.Classes.Contains("list") && b.Bounds.Width > 0).Select(b => In(b, window)).ToList();
                app.Shot("portrait-board-columns");
                if (lists.Count < 2) problems.Add($"Board: {lists.Count} lists drawn, every list stacked wanted");
                if (lists.Any(r => r.Right > window.Bounds.Width + 1)) problems.Add("Board: a column sticks out past the window");
            }
        }
        foreach (var e in AllowedSideScrollers.Where(e => !used.Contains(e))) problems.Add($"{e.Section}: the allow-list names a {e.Content} scroller nothing draws any more; remove the entry");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [AvaloniaFact]
    public async Task The_side_scroll_check_names_a_wide_scroller_by_its_section()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        var wide = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Width = 300, Height = 100, Content = new Border { Width = 2000, Height = 50 } };
        var host = window.GetVisualDescendants().OfType<ProjectView>().First(p => p.IsVisible).GetVisualDescendants().OfType<Panel>().First(p => p.IsVisible);
        host.Children.Add(wide);
        await DargApp.Settle();
        try
        {
            var found = SideScrollers(window, "Board");
            Assert.Contains(found, f => f.StartsWith("Board: a scroller 300 wide holds 2000") && f.Contains("content=Border"));
        }
        finally { host.Children.Remove(wide); }
    }

    [AvaloniaFact]
    public async Task The_board_stacks_its_lists_in_a_tall_window_with_cards_running_left_to_right_and_the_name_down_the_edge()
    {
        using var app = DargApp.Make();
        await app.Start();
        for (int i = 1; i <= 3; i++) app.Card($"portrait todo card {i}", "To Do");
        app.Card("portrait second card", "In Progress");
        app.Project.OpenCommand.Execute("Board");
        var window = app.Window;
        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        var board = app.Project.Board!;
        await app.Until(() => board.Lists.Count > 2 && board.Lists.SelectMany(l => l.Cards).Count() >= 4, "the lists and cards");
        List<Border> Shown() => window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("list") && b.DataContext is ListViewModel && b.IsVisible && b.Bounds.Width > 0 && b.GetVisualAncestors().All(a => a is not Control { IsVisible: false })).ToList();
        List<Border> Titles() => window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.Classes.Contains("sidetitle") && b.IsEffectivelyVisible && b.Bounds.Width > 0).ToList();
        var wide = Shown().ToDictionary(b => ((ListViewModel)b.DataContext!).Id, b => In(b, window));
        Assert.True(wide.Count > 2, $"wide: every list shows ({wide.Count})");
        Assert.Empty(Titles());
        Assert.True(wide.Values.Select(r => Math.Round(r.Y)).Distinct().Count() == 1, "wide: lists sit side by side");

        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        await app.Until(() => Titles().Count == wide.Count, $"a sideways title on each list ({Titles().Count} of {wide.Count})");
        await DargApp.Settle(300);
        app.Shot("portrait-board-stacked");
        var lists = Shown().Select(b => (b, r: In(b, window))).OrderBy(x => x.r.Y).ToList();
        Assert.Equal(wide.Count, lists.Count);
        // stacked: each one below the one before, each the full width, none past the window
        for (int i = 0; i < lists.Count; i++)
        {
            Assert.True(lists[i].r.Width > 800, $"a list fills the width: {lists[i].r}");
            Assert.True(lists[i].r.Right <= window.Bounds.Width + 1, $"a list sticks out: {lists[i].r}");
            if (i > 0) Assert.True(lists[i - 1].r.Bottom <= lists[i].r.Y + 1, $"lists overlap: {lists[i - 1].r} {lists[i].r}");
        }
        Assert.Empty(SideScrollers(window, "Board"));

        // cards in a list run left to right: the To Do cards share a line and climb in x
        var todo = lists.First(x => ((ListViewModel)x.b.DataContext!).Cards.Count >= 3).b;
        var tiles = todo.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("tile") && b.IsEffectivelyVisible && b.Bounds.Width > 0).Select(b => In(b, window)).OrderBy(r => r.X).ToList();
        Assert.True(tiles.Count >= 3, $"the list's cards show ({tiles.Count})");
        var linesOfCards = tiles.GroupBy(r => Math.Round(r.Y)).OrderBy(g => g.Key).Select(g => g.OrderBy(r => r.X).ToList()).ToList();
        Assert.True(linesOfCards[0].Count >= 2, $"cards sit side by side on a line: {string.Join(" ", tiles)}");
        foreach (var line in linesOfCards)
            for (int i = 1; i < line.Count; i++) Assert.True(line[i - 1].Right <= line[i].X + 1, $"cards run left to right: {line[i - 1]} then {line[i]}");
        foreach (var line in linesOfCards.Skip(1)) Assert.True(line[0].X <= linesOfCards[0][0].X + 1, "a wrapped line starts again at the left");
        // the name runs sideways down the list's left edge: rotated, taller than wide, at the list's left side
        foreach (var title in Titles())
        {
            var box = In(title, window);
            var owner = lists.First(x => x.b.DataContext == title.DataContext).r;
            Assert.True(box.X <= owner.X + 2, $"the title sits on the list's left edge: {box} in {owner}");
            var turned = title.GetVisualDescendants().OfType<LayoutTransformControl>().First();
            Assert.IsType<Avalonia.Media.RotateTransform>(turned.LayoutTransform);
            Assert.True(In(turned, window).Height > In(turned, window).Width, $"the name reads down the edge: {In(turned, window)}");
        }
        var names = Titles().SelectMany(t => t.GetVisualDescendants().OfType<TextBlock>()).Select(t => t.Text).ToList();
        Assert.Contains("Backlog", names);

        board.SplitByState = true;
        await DargApp.Settle(300);
        app.Shot("portrait-board-stacked-by-state");
        Assert.Empty(SideScrollers(window, "Board by state"));
        var splitBox = Shown().Select(b => In(b, window)).ToList();
        foreach (var g in window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("list") && b.DataContext is StateGroup && b.IsVisible && b.Bounds.Width > 0))
            Assert.True(In(g, window).Right <= window.Bounds.Width + 1, $"a state column sticks out: {In(g, window)}");
        board.SplitByState = false;

        window.Width = 1400; window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        Assert.Equal(wide.Count, Shown().Count);
        Assert.Empty(Titles());
        Assert.Single(Shown().Select(b => Math.Round(In(b, window).Y)).Distinct());
    }
    [AvaloniaFact]
    public async Task An_open_card_panel_sits_under_the_lists_in_a_tall_window_and_beside_them_in_a_wide_one()
    {
        using var app = DargApp.Make();
        await app.Start();
        var card = app.Card("portrait panel card", "To Do", string.Join("\n\n", Enumerable.Range(1, 120).Select(i => $"Paragraph {i}: a long card body that is meant to make the open panel far taller than the window.")));
        app.Project.OpenCommand.Execute("Board");
        await DargApp.Settle();
        var window = app.Window;
        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        var board = app.Project.Board!;
        await app.Until(() => board.Lists.SelectMany(l => l.Cards).Any(c => c.Id == card.Id), "the card to be listed");
        board.Open(board.Lists.SelectMany(l => l.Cards).First(c => c.Id == card.Id));
        await DargApp.Settle(300);
        Border? Find() => window.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.IsVisible && b.Width == 400 && Grid.GetColumn(b) == 1);
        await app.Until(() => board.IsEditing && Find() is not null, $"the card panel to show (editing {board.IsEditing})");
        var panel = Find()!;
        var lists = panel.GetVisualAncestors().OfType<Grid>().First().Children.OfType<Control>().First(c => Grid.GetColumn(c) == 0);
        Assert.True(In(lists, window).Right <= In(panel, window).X + 1, "wide: panel beside the lists");

        window.Width = 900; window.Height = 1300;
        await DargApp.Settle();
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as portrait");
        await DargApp.Settle(300);
        var p = In(panel, window); var l = In(lists, window);
        app.Shot("portrait-board-panel");
        Assert.True(l.Bottom <= p.Y + 1, $"lists {l} above panel {p}");
        Assert.True(p.Width > 800 && l.Width > 800 && p.Height > 100, $"nothing squeezed: lists {l}, panel {p}");
        Assert.True(l.Height >= Portrait.ListsMinHeight - 1, $"lists keep their floor of {Portrait.ListsMinHeight} under a very long card: lists {l}, panel {p}");
        Assert.True(p.Height <= 1300 * 0.55 + 1, $"panel stays within its cap: {p}");
        Assert.Contains(panel.GetVisualDescendants().OfType<ScrollViewer>(), s => s.Extent.Height > s.Viewport.Height + 1);


        window.Width = 1400; window.Height = 900;
        await DargApp.Settle();
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        Assert.True(In(lists, window).Right <= In(panel, window).X + 1, "wide again: panel beside the lists");
        Assert.Equal(400, panel.Bounds.Width, 1);
    }

    [Theory]
    [InlineData(1300, 715)]
    [InlineData(1000, 550)]
    [InlineData(600, 300)]
    [InlineData(400, 100)]
    [InlineData(250, 0)]
    public void The_panel_under_the_lists_leaves_them_their_minimum_height(double height, double cap)
    {
        Assert.Equal(cap, Portrait.PanelCap(height), 3);
        Assert.True(height - Portrait.PanelCap(height) >= Math.Min(height, Portrait.ListsMinHeight) - 0.001);
    }
}
