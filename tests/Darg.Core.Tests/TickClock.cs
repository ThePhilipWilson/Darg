namespace Darg.Core.Tests;

/// <summary>A clock a test moves by hand: its timestamp is whatever the function says, counted in Stopwatch ticks.</summary>
public sealed class TickClock(Func<long> ticks) : TimeProvider
{
    public override long GetTimestamp() => ticks();
    public override long TimestampFrequency => global::System.Diagnostics.Stopwatch.Frequency;
}
