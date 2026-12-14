using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>The test's <see cref="IUiTimers"/> (WOR-0491): nothing runs by itself; <see cref="Fire"/> plays a tick of every
/// running timer made with that interval, so a feature's timer-driven behaviour is tested without waiting.</summary>
public sealed class FakeUiTimers : IUiTimers
{
    public List<FakeTimer> Made { get; } = [];

    public IUiTimer Create(TimeSpan interval, Action tick, bool render = false)
    {
        var t = new FakeTimer(interval, tick);
        Made.Add(t);
        return t;
    }

    /// <summary>One tick of each timer that is running.</summary>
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
