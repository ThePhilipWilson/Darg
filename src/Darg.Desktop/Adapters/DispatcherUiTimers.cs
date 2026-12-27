using Avalonia.Threading;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Adapters;

public sealed class DispatcherUiTimers : IUiTimers
{
    public IUiTimer Create(TimeSpan interval, Action tick, bool render = false, UiPriority? priority = null)
    {
        var t = new DispatcherTimer(render ? DispatcherPriority.Render : priority switch { UiPriority.Input => DispatcherPriority.Input, UiPriority.Normal => DispatcherPriority.Normal, UiPriority.Loaded => DispatcherPriority.Loaded, _ => DispatcherPriority.Background }) { Interval = interval };
        t.Tick += (_, _) => tick();
        return new Wrapped(t);
    }

    sealed class Wrapped(DispatcherTimer timer) : IUiTimer
    {
        public TimeSpan Interval { get => timer.Interval; set => timer.Interval = value; }
        public bool IsEnabled => timer.IsEnabled;
        public void Start() => timer.Start();
        public void Stop() => timer.Stop();
    }
}
