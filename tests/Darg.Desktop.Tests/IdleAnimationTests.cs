using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0333: an idle Darg used a fifth of a core. Most of it was Fettle's bob and blink, animations that never
/// end, which keep Avalonia drawing every frame whether anything changes or not. Fettle now sits still and blinks now and
/// then (<see cref="Beat"/>), and no endless animation may apply at rest.</summary>
public class IdleAnimationTests
{
    static IEnumerable<Style> StylesIn(IStyle style)
    {
        if (style is Style s) yield return s;
        foreach (var child in style.Children)
            foreach (var inner in StylesIn(child)) yield return inner;
    }

    [AvaloniaFact]
    public async Task No_endless_animation_applies_unless_something_is_working()
    {
        using var app = DargApp.Make();
        await app.Start();
        var endless = Application.Current!.Styles.SelectMany(StylesIn)
            .Where(s => s.Animations.OfType<Animation>().Any(a => a.IterationCount.IsInfinite))
            .Select(s => s.Selector?.ToString() ?? "")
            .ToList();
        Assert.NotEmpty(endless); // the working states still animate, so the walk did find App.axaml's styles
        // .working is an agent (or Fettle) mid-turn: drawing every frame then is the point, and it ends with the turn
        Assert.All(endless, sel => Assert.Contains(".working", sel));
    }

    [AvaloniaFact]
    public async Task Fettle_blinks_now_and_then_and_rests_between()
    {
        using var app = DargApp.Make();
        await app.Start();
        var critter = app.Window.FindControl<Button>("MascotCritter")!;
        await app.Until(() => critter.Classes.Contains(Beat.Class), "Fettle to blink", seconds: 15);
        await app.Until(() => !critter.Classes.Contains(Beat.Class), "the blink to end", seconds: 5);
    }
}
