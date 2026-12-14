using Avalonia.Threading;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Adapters;

/// <summary>The one real <see cref="IUiTimers"/>: Avalonia's dispatcher timer (WOR-0491).</summary>
public sealed class DispatcherUiTimers : IUiTimers
{
    public IUiTimer Create(TimeSpan interval, Action tick, bool render = false)
    {
        var t = new DispatcherTimer(render ? DispatcherPriority.Render : DispatcherPriority.Background) { Interval = interval };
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
