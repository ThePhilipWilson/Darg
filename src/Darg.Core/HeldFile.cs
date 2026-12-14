namespace Darg.Core.Platform;

/// <summary>Waiting out a card file another reader or writer holds for a moment (a board pass reading it, a sync round, an
/// agent's edit): the write is tried again every <c>every</c> (100 ms) while the failure is a file in use, up to
/// <c>within</c>, then the failure is thrown. WOR-0253's move to done, WOR-0392's decision answer and QA notes. Only for
/// writes that are safe to repeat. Blocks for as long as the file is held.</summary>
public static class HeldFile
{
    /// <summary>How long a person's pick (a decision's answer, Send back) waits on a held card file before saying it
    /// couldn't write (WOR-0392): a board pass or a sync holds one for milliseconds, so the wait is that long as a rule.</summary>
    public static readonly TimeSpan ClickWait = TimeSpan.FromSeconds(3);

    /// <summary>An IOException that a moment's wait may clear: a file in use, not one missing.</summary>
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

    /// <summary>Waits <paramref name="by"/> on the clock given: a blocking wait on a timer it makes, so a fake clock moves it.</summary>
    static void Pause(TimeSpan by, TimeProvider clock) => Task.Delay(by, clock).GetAwaiter().GetResult();
}
