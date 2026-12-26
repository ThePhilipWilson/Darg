using Darg.Core;

namespace Darg.Core.Tests;

public sealed class FakeProcessProbe : IProcessProbe
{
    readonly Dictionary<int, long?> _live = [];

    public FakeProcessProbe(int current = 100, long? started = 5_000_000_000) { CurrentId = current; _live[current] = started; }

    public int CurrentId { get; }

    public FakeProcessProbe Running(int pid, long? started) { _live[pid] = started; return this; }

    public FakeProcessProbe Gone(int pid) { _live.Remove(pid); return this; }

    public ProcessLook Look(int pid) => _live.TryGetValue(pid, out var s) ? new(true, s) : new(false, null);
}
