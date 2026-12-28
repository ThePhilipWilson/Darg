namespace Darg.Core.Platform;

public static class HeldFile
{
    public static readonly TimeSpan ClickWait = TimeSpan.FromSeconds(3);

    public static bool Busy(IOException e) =>
        e is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException or EndOfStreamException);

    public static T Retry<T>(Func<T> write, TimeSpan within, TimeSpan? every = null, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        var until = clock.GetUtcNow() + within;
        while (true)
        {
            try { return write(); }
            catch (IOException e) when (Busy(e) && clock.GetUtcNow() < until) { Pause(every ?? TimeSpan.FromMilliseconds(100), clock); }
        }
    }

    public static void Retry(Action write, TimeSpan within, TimeSpan? every = null, TimeProvider? clock = null) =>
        Retry(() => { write(); return true; }, within, every, clock);

    internal static void Pause(TimeSpan by, TimeProvider clock) => Task.Delay(by, clock).GetAwaiter().GetResult();
}
