namespace Darg.Core.Git;

/// <summary>How a wait for agents' turns to end came out: every turn ended (<see cref="TurnsEnded"/>), the wait gave up at
/// its limit, or it was stopped (Leave anyway, Stay open). <see cref="Agents"/> are the live agents as the wait last read
/// them; <see cref="StillWorking"/> those of them still mid-turn.</summary>
public sealed record LeavingWaitResult(bool TurnsEnded, bool Stopped, IReadOnlyList<LeavingAgent> Agents, TimeSpan Waited)
{
    public IReadOnlyList<LeavingAgent> StillWorking => [.. Agents.Where(LeavingWait.Holds)];
    public bool GaveUp => !TurnsEnded && !Stopped;

    /// <summary>What to say when the wait gave up: how long it waited, who is still mid-turn, and that leaving anyway ends
    /// their turns. Null when the turns ended or the wait was stopped.</summary>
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

/// <summary>The leaving check's wait step (LEA-0004; the plan's answer: wait for the turn to end, up to a limit, or Leave
/// anyway): holds while any agent is mid-turn (<see cref="LeavingAgentState.Working"/>), reading the agents again every
/// <see cref="Every"/>, until none is or <see cref="Limit"/> has passed. Only a turn ends by itself: an agent waiting on
/// the person, on a usage reset, to start or on a background task of its own doesn't hold it (those can wait hours), so
/// they stay findings and the person decides.</summary>
public static class LeavingWait
{
    /// <summary>The longest the check waits for turns to end before handing back to the person.</summary>
    public static TimeSpan Limit { get; set; } = TimeSpan.FromMinutes(10);
    /// <summary>How often the agents are read again while waiting.</summary>
    public static TimeSpan Every { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>An agent the wait holds for: one mid-turn, whose turn ends by itself.</summary>
    public static bool Holds(LeavingAgent a) => a.State == LeavingAgentState.Working;

    /// <summary>Waits while any of <paramref name="agents"/>() is mid-turn, up to <paramref name="limit"/> (default
    /// <see cref="Limit"/>). <paramref name="agents"/> is read on the caller's context (the UI thread, for the app's view
    /// models), first at once, so with nothing mid-turn it returns without waiting. <paramref name="changed"/> is told
    /// each time the list read differs from the one before, for a panel to redraw. Stopping through
    /// <paramref name="stop"/> returns with <see cref="LeavingWaitResult.Stopped"/>, never throws.</summary>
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

    /// <summary>A wait's length as a person says it: "10 minutes", "1 minute", "45 seconds".</summary>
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
