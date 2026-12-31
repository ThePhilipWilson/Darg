using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class HeaderHoverTests
{
    static string Paint(IBrush? b) => b is ISolidColorBrush s ? s.Color.ToString() : b?.GetType().Name ?? "none";

    [AvaloniaFact]
    public async Task Top_bar_buttons_look_the_same_when_hovered_in_every_theme()
    {
        using var app = DargApp.Make();
        await app.Start();

        foreach (var theme in Themes.All)
        {
            await app.Api("theme", new { theme = theme.Id });
            await DargApp.Settle();
            HeadlessWindowExtensions.MouseMove(app.Window, new Point(5, 400));
            await DargApp.Settle();

            foreach (var label in new[] { "Tools", "Settings", "Setup" }.Append("RESTART"))
            {
                var button = app.Window.GetVisualDescendants().OfType<Button>().First(b =>
                    label == "RESTART" ? b.Name == "RestartButton" : Avalonia.Automation.AutomationProperties.GetName(b) == label);
                var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
                var before = (Paint(presenter.Background), Paint(presenter.Foreground), presenter.Bounds);

                var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), app.Window)!.Value;
                HeadlessWindowExtensions.MouseMove(app.Window, at);
                await DargApp.Settle();
                Assert.True(button.IsPointerOver, $"{theme.Id}/{label}: the pointer should be over the button");
                var after = (Paint(presenter.Background), Paint(presenter.Foreground), presenter.Bounds);
                HeadlessWindowExtensions.MouseMove(app.Window, new Point(5, 400));
                await DargApp.Settle();

                Assert.True(before == after, $"{theme.Id}/{label}: hovering changed it from {before} to {after}");
            }
        }
    }
}

public class TopBarTests
{
    [AvaloniaFact]
    public async Task Header_buttons_are_icons_with_tips_and_tabs_overflow_into_a_more_menu()
    {
        using var app = DargApp.Make();
        await app.Start();
        foreach (var name in new[] { "Settings", "Setup", "Tools" })
        {
            var b = app.Window.GetVisualDescendants().OfType<Button>().First(x => Avalonia.Automation.AutomationProperties.GetName(x) == name);
            var text = (string)b.Content!;
            Assert.True(text.Length <= 2, $"{name} should be an icon only, was '{text}'");
            Assert.Contains(name, ToolTip.GetTip(b)?.ToString());
        }
        var tabs = app.Window.FindControl<ListBox>("ProjectTabs")!;
        var sv = tabs.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, sv.HorizontalScrollBarVisibility);
        var row = app.Window.GetVisualDescendants().OfType<Darg.Desktop.Views.OverflowRow>().Single(r => r.What == "projects");
        Assert.Equal("MoreProjects", row.More.Name);
    }
}
