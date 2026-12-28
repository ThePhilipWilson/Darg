namespace Darg.Core.Tests;

// A clock whose pauses (Task.Delay on it) end at once and are written down, so a test of a retry loop waits no wall time
// and can say which pauses the code asked for.
public sealed class ClockInstantSleep : TimeProvider
{
    readonly List<TimeSpan> _pauses = [];
    DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    public IReadOnlyList<TimeSpan> Pauses { get { lock (_pauses) return [.. _pauses]; } }

    public override DateTimeOffset GetUtcNow() { lock (_pauses) return _now; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) { var t = new Instant(this, callback, state); t.Change(dueTime, period); return t; }

    sealed class Instant(ClockInstantSleep owner, TimerCallback callback, object? state) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime < TimeSpan.Zero) return true;
            lock (owner._pauses) { owner._pauses.Add(dueTime); owner._now += dueTime; }
            Task.Run(() => callback(state));
            return true;
        }

        public void Dispose() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

