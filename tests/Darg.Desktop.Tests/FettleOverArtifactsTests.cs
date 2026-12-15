using Darg.Core.Platform.Adapters;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0480: the Artifacts section's page is a native window, which Fettle can't draw over, so the page
/// keeps clear of Fettle's critter and box, and the line Fettle's messages carry names the open artifact.</summary>
public class FettleOverArtifactsTests
{
    [AvaloniaFact]
    public async Task The_artifact_page_leaves_room_for_Fettle_and_the_context_line_names_it()
    {
        using var app = DargApp.Make();
        var file = Path.Combine(ArtifactStore.AgentFolder("proj", "a1", app.Home, DiskFileStore.Instance), "picks.html");
        File.WriteAllText(file, "<html><head><title>Logo picks</title></head><body></body></html>");
        await app.Start();
        await app.Api("show", new { project = "proj", artifact = file });
        await app.Until(() => app.Project.Artifacts?.Selected is not null, "the artifact open");

        var where = await app.Api("where");
        Assert.Contains("Proj › Artifacts", where);
        Assert.Contains("artifact \"Logo picks\" open", where);

        app.Main.Mascot.Open = true;
        var art = app.Project.Artifacts!;
        await app.Until(() => art.WebInset.Right > 0, "the page kept clear of Fettle's box");

        var host = art.WebHost!;
        var root = (Avalonia.Controls.Control)app.Window.Content!;
        var area = new Rect(host.TranslatePoint(default, root)!.Value, host.Bounds.Size);
        var page = new Rect(area.X + art.WebInset.Left, area.Y, area.Width - art.WebInset.Left - art.WebInset.Right, area.Height);
        var stack = app.Window.FindControl<Control>("MascotStack")!;
        var fettle = new Rect(stack.TranslatePoint(default, root)!.Value, stack.Bounds.Size);
        Assert.False(page.Intersects(fettle), $"page {page} runs under Fettle {fettle}");
        Assert.True(stack.IsVisible);
        Assert.Equal("", app.Crashes());
    }
}
