namespace Darg.Core.Git;

public sealed record LeavingWaitResult(bool TurnsEnded, bool Stopped, IReadOnlyList<LeavingAgent> Agents, TimeSpan Waited)
{
    public IReadOnlyList<LeavingAgent> StillWorking => [.. Agents.Where(LeavingWait.Holds)];
    public bool GaveUp => !TurnsEnded && !Stopped;

    public string? Sentence
    {
        get
        {
            if (!GaveUp) return null;
            var still = StillWorking;
            var who = still.Count == 1 ? $"{still[0].Name}{LeavingCheck.AgentWhere(still[0])} is" : $"{still.Count} agents are";
            return $"Waited {LeavingWait.Say(Waited)} and {who} still mid-turn; leaving anyway ends {(still.Count == 1 ? "that turn" : "those turns")} unfinished.";
        }
    }
}

public static class LeavingWait
{
    public static TimeSpan Limit { get; set; } = TimeSpan.FromMinutes(10);
    public static TimeSpan Every { get; set; } = TimeSpan.FromMilliseconds(250);

    public static bool Holds(LeavingAgent a) => a.State == LeavingAgentState.Working;

    public static async Task<LeavingWaitResult> Run(Func<IReadOnlyList<LeavingAgent>> agents, TimeSpan? limit = null,
        CancellationToken stop = default, Action<IReadOnlyList<LeavingAgent>>? changed = null, TimeProvider? clock = null)

    {
        var max = limit ?? Limit;
        clock ??= TimeProvider.System;
        var started = clock.GetUtcNow();
        var now = agents();
        while (true)
        {
            var waited = clock.GetUtcNow() - started;
            if (!now.Any(Holds)) return new(true, false, now, waited);
            if (stop.IsCancellationRequested) return new(false, true, now, waited);
            if (waited >= max) return new(false, false, now, waited);
            try { await Task.Delay(Min(Every, max - waited), clock, stop); }
            catch (OperationCanceledException) { }
            var next = agents();
            if (!next.SequenceEqual(now)) changed?.Invoke(next);
            now = next;
        }
    }

    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    public static string Say(TimeSpan t)
    {
        if (t.TotalMinutes >= 1)
        {
            var m = (int)Math.Round(t.TotalMinutes);
            return m == 1 ? "1 minute" : $"{m} minutes";
        }
        var s = Math.Max(1, (int)Math.Round(t.TotalSeconds));
        return s == 1 ? "1 second" : $"{s} seconds";
    }
}
