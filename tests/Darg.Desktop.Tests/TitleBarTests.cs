using Avalonia;
using Avalonia.Controls.Chrome;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace Darg.Desktop.Tests;

public class TitleBarTests
{
    [AvaloniaFact]
    public async Task The_empty_part_of_the_top_bar_is_hit_and_belongs_to_the_title_bar()
    {
        using var app = DargApp.Make();
        await app.Start();
        var w = app.Window;
        var hit = w.GetVisualAt(new Point(w.Bounds.Width / 2, 20), x => x.IsVisible && x is not Avalonia.Controls.Primitives.Popup);
        Assert.NotNull(hit);
        var role = (hit as Avalonia.Visual)!.GetSelfAndVisualAncestors().OfType<AvaloniaObject>()
            .Select(o => o.GetValue(WindowDecorationProperties.ElementRoleProperty)).First(r => r != WindowDecorationsElementRole.None);
        Assert.Equal(WindowDecorationsElementRole.TitleBar, role);
    }

    [AvaloniaFact]
    public async Task The_header_shows_the_circle_mark()
    {
        using var app = DargApp.Make();
        await app.Start();
        var img = app.Window.GetVisualDescendants().OfType<Avalonia.Controls.Image>()
            .First(i => i.Source is Avalonia.Media.Imaging.Bitmap);
        var bmp = (Avalonia.Media.Imaging.Bitmap)img.Source!;
        Assert.Equal(bmp.PixelSize.Width, bmp.PixelSize.Height);
        Assert.Equal(img.Bounds.Width, img.Bounds.Height, 1);
        Assert.Equal(Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality, Avalonia.Media.RenderOptions.GetBitmapInterpolationMode(img));
        app.Shot("header-mark");
    }
}
