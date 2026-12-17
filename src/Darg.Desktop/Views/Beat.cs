using System;
using Avalonia.Controls;
using Darg.Desktop.ViewModels;
using Avalonia.Threading;

namespace Darg.Desktop.Views;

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
        _control.Classes.Remove(Class);
        _control.Classes.Add(Class);
        _off.Stop();
        _off.Start();
    }

    public static void On(Control control, IUiTimers? timers = null) => _ = new Beat(control, timers ?? UiTimers.Real);
}
