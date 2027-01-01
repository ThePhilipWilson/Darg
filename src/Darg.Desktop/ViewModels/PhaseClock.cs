using System.Threading;

namespace Darg.Desktop.ViewModels;

static class PhaseClock
{
    static readonly object Gate = new();
    static readonly List<(AgentViewModel Agent, SynchronizationContext? Ui)> Active = [];
    static readonly Lazy<ITimer> Timer = new(() => TimeProvider.System.CreateTimer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
    static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    internal static void Start(AgentViewModel agent)
    {
        lock (Gate)
        {
            if (Active.Any(a => ReferenceEquals(a.Agent, agent))) return;
            Active.Add((agent, SynchronizationContext.Current));
            Timer.Value.Change(Every, Every);
        }
    }

    internal static void Stop(AgentViewModel agent)
    {
        lock (Gate)
        {
            Active.RemoveAll(a => ReferenceEquals(a.Agent, agent));
            if (Active.Count == 0 && Timer.IsValueCreated) Timer.Value.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    static void Tick()
    {
        (AgentViewModel Agent, SynchronizationContext? Ui)[] now;
        lock (Gate) now = [.. Active];
        foreach (var (agent, ui) in now)
        {
            agent.StallTick();
            if (ui is null) agent.PhaseTick();
            else ui.Post(_ => agent.PhaseTick(), null);
        }
    }
}