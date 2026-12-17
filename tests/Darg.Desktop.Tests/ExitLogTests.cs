using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class ExitLogTests
{
    static string[] Lines(DargApp app) =>
        File.Exists(ExitLog.PathIn(app.Home)) ? File.ReadAllLines(ExitLog.PathIn(app.Home)) : [];

    [AvaloniaFact]
    public async Task A_close_from_outside_says_so()
    {
        using var app = DargApp.Make();
        await app.Start();
        var hook = (Func<WindowCloseReason, bool>)typeof(Avalonia.Platform.IWindowImpl).GetProperty("Closing")!.GetValue(app.Window.PlatformImpl)!;
        hook(WindowCloseReason.WindowClosing);
        var line = Assert.Single(Lines(app));
        Assert.Contains($"pid {Environment.ProcessId} · closing: a close from outside Darg's code", line);
        Assert.Contains("(WindowClosing)", line);
    }

    [AvaloniaFact]
    public async Task The_title_bar_close_says_so()
    {
        using var app = DargApp.Make();
        await app.Start();
        var close = app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("caption") && b.Classes.Contains("close"));
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DargApp.Settle();
        var line = Assert.Single(Lines(app));
        Assert.Contains("closing: the × in Darg's title bar", line);
    }
}
