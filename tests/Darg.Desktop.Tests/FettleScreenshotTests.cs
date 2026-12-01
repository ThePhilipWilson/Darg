using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0256: 📷 in Fettle's box takes a screenshot of the app and attaches it to the message being typed.</summary>
public class FettleScreenshotTests
{
    [AvaloniaFact]
    public async Task The_camera_button_saves_a_picture_of_the_window_and_names_it_in_the_box()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Main.Mascot.Open = true;
        await DargApp.Settle();

        app.Main.Mascot.Compose = "why is this red?";
        var cam = app.Window.GetVisualDescendants().OfType<Button>().First(b =>
            b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Attach screenshot to Fettle");
        cam.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DargApp.Settle();

        var compose = app.Main.Mascot.Compose;
        Assert.StartsWith("why is this red?", compose);
        var m = System.Text.RegularExpressions.Regex.Match(compose, @"\[screenshot of Darg: (.+\.png)\]");
        Assert.True(m.Success, "no screenshot line in the box: " + compose);
        var path = m.Groups[1].Value;
        Assert.True(File.Exists(path), path);
        Assert.True(new FileInfo(path).Length > 1000, "the picture is empty");
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(path).Take(4).ToArray());
    }
}
