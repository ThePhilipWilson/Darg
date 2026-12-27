using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public sealed class FakeUiTimers : IUiTimers
{
    public List<FakeTimer> Made { get; } = [];

    public IUiTimer Create(TimeSpan interval, Action tick, bool render = false, UiPriority? priority = null)
    {
        var t = new FakeTimer(interval, tick);
        Made.Add(t);
        return t;
    }

    public void Fire() { foreach (var t in Made.Where(t => t.IsEnabled).ToList()) t.Tick(); }

    public sealed class FakeTimer(TimeSpan interval, Action tick) : IUiTimer
    {
        public TimeSpan Interval { get; set; } = interval;
        public bool IsEnabled { get; private set; }
        public void Start() => IsEnabled = true;
        public void Stop() => IsEnabled = false;
        public void Tick() => tick();
    }
}
