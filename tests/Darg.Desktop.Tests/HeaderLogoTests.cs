using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0465: the header shows the logo's d (darg.png) in every theme.</summary>
public class HeaderLogoTests
{
    [AvaloniaFact]
    public async Task Header_shows_the_logo_in_every_theme()
    {
        using var app = DargApp.Make();
        await app.Start();
        foreach (var theme in Themes.All)
        {
            await app.Api("theme", new { theme = theme.Id });
            await DargApp.Settle();
            var logo = app.Window.GetVisualDescendants().OfType<Image>()
                .First(i => Avalonia.Automation.AutomationProperties.GetName(i) == "Darg");
            Assert.NotNull(logo.Source);
            Assert.True(logo.Bounds.Height >= 30 && logo.Bounds.Width >= 30, $"{theme.Id}: logo drawn at {logo.Bounds}");
            app.Shot($"header-logo-{theme.Id}");
        }
    }
}
