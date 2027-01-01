using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

public class FettleInlineTests
{
    static Rect In(Control c, Control root) => new(c.TranslatePoint(default, root) ?? default, c.Bounds.Size);

    [AvaloniaFact]
    public async Task Fettle_is_a_section_along_the_bottom_in_a_narrow_window_and_pops_out_in_a_wide_one()
    {
        using var app = DargApp.Make();
        await app.Start();
        var window = app.Window;
        var root = (Control)window.Content!;
        var stack = window.FindControl<Control>("MascotStack")!;
        var bubble = window.FindControl<Control>("MascotBubble")!;
        var content = window.FindControl<Control>("MascotScroll")!;

        window.Width = 1400; window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide");
        app.Main.Mascot.Open = true;
        await DargApp.Settle(300);
        Assert.Equal(1, Grid.GetRow(stack));
        Assert.Equal(400, bubble.Bounds.Width);
        Assert.True(In(stack, root).Right < root.Bounds.Width, "the pop-out keeps its margin from the right edge");
        app.Shot("fettle-wide-popout");

        window.Width = 520; window.Height = 900;
        await app.Until(() => Portrait.GetIsPortrait(window), "the window to count as narrow");
        await DargApp.Settle(400);
        Assert.Equal(2, Grid.GetRow(stack));
        var where = In(stack, root);
        Assert.True(where.Bottom <= root.Bounds.Height + 1, $"Fettle is inside the window: {where}");
        Assert.True(where.Width > root.Bounds.Width - 30, $"Fettle spans the window: {where}");
        var project = In(window.FindControl<Control>("TabStrip")!, root);
        Assert.True(where.Y > project.Bottom, "Fettle sits below the content, not over it");
        Assert.True(bubble.Bounds.Width > window.Bounds.Width - 30, $"the chat box spans the window: {bubble.Bounds}");
        var box = window.FindControl<TextBox>("MascotBox")!;
        Assert.True(box.IsVisible && box.Bounds.Width > 100, "the message box can be typed into");

        app.Main.Mascot.Compose = "hello there";
        app.Main.Mascot.SendCommand.Execute(null);
        await app.Until(() => app.Prompts().Any(p => p.Contains("hello there")), "a message sent from the inline box to reach claude");
        await DargApp.Settle(400);
        Assert.True(In(stack, root).Bottom <= root.Bounds.Height + 1, "the chat stays inside the window once it has a reply");
        app.Shot("fettle-narrow-inline");

        window.Width = 1400; window.Height = 900;
        await app.Until(() => !Portrait.GetIsPortrait(window), "the window to count as wide again");
        await DargApp.Settle(300);
        Assert.Equal(1, Grid.GetRow(stack));
        Assert.Equal(400, bubble.Bounds.Width);
        Assert.Equal(380, content.MaxHeight);
        Assert.Equal("", app.Crashes());
    }
}