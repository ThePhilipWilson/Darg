using System;
using Avalonia.Controls;
using Darg.Desktop.ViewModels;
using Avalonia.Threading;

namespace Darg.Desktop.Views;

/// <summary>WOR-0333: a moment now and then on a control that would otherwise animate forever. Every
/// <see cref="Every"/> it gives the control the class <see cref="Class"/> for <see cref="For"/>, so a style on that
/// class plays a short animation once (Fettle's blink). An animation with IterationCount Infinite keeps Avalonia's
/// render loop drawing every frame whether anything changes or not: Fettle's idle bob and blink alone held an idle
/// Darg at about 0.13 of a core. Between moments nothing animates, so nothing is drawn. The timer runs only while the
/// control is in a window, so a closed window never stays alive through it.</summary>
public sealed class Beat
{
    public const string Class = "beat";
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(4.3);
    public static readonly TimeSpan For = TimeSpan.FromMilliseconds(300);

    readonly Control _control;
    readonly IUiTimer _timer;
    readonly IUiTimer _off;

    Beat(Control control, IUiTimers timers)
    {
        _control = control;
        _off = timers.Create(For, () => { _off!.Stop(); _control.Classes.Remove(Class); });
        _timer = timers.Create(Every, Tick);
        control.AttachedToVisualTree += (_, _) => _timer.Start();
        control.DetachedFromVisualTree += (_, _) => { _timer.Stop(); _off.Stop(); _control.Classes.Remove(Class); };
        if (TopLevel.GetTopLevel(control) is not null) _timer.Start();
    }

    void Tick()
    {
        _control.Classes.Remove(Class); // a fresh add starts the style's animation again
        _control.Classes.Add(Class);
        _off.Stop();
        _off.Start();
    }

    /// <summary>Starts the beat on <paramref name="control"/>; it stops and starts with the control's place in a window.</summary>
    public static void On(Control control, IUiTimers? timers = null) => _ = new Beat(control, timers ?? UiTimers.Real);
}
