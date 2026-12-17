namespace Darg.Core.Tests;

public sealed class TickClock(Func<long> ticks) : TimeProvider
{
    public override long GetTimestamp() => ticks();
    public override long TimestampFrequency => global::System.Diagnostics.Stopwatch.Frequency;
}
