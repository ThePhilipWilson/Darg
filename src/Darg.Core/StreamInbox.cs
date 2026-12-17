using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Darg.Core.Agents;

public sealed class StreamInbox
{
    public static readonly TimeSpan DefaultEvery = TimeSpan.FromMilliseconds(40);

    readonly ConcurrentQueue<(AgentEvent Event, long Read)> _queue = new();
    readonly Action<Action> _post;
    readonly Action<IReadOnlyList<(AgentEvent Event, long Read)>> _deliver;
    readonly TimeProvider _clock;
    int _later;

    public TimeSpan Every { get; }

    public Func<TimeSpan>? Pace { get; set; }

    public static TimeSpan PaceFor(int chars) =>
        TimeSpan.FromMilliseconds(Math.Min(250, DefaultEvery.TotalMilliseconds + chars / 100.0));

    public StreamInbox(Action<Action> post, Action<IReadOnlyList<(AgentEvent Event, long Read)>> deliver, TimeSpan? every = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _post = post;
        _deliver = deliver;
        Every = every ?? DefaultEvery;
    }

    public void Add(AgentEvent e)
    {
        _queue.Enqueue((e, _clock.GetTimestamp()));
        if (e is not AssistantDelta) { _post(Deliver); return; }
        if (Interlocked.Exchange(ref _later, 1) == 1) return;
        _ = Task.Delay(Pace?.Invoke() ?? Every, _clock).ContinueWith(_ => _post(() => { Volatile.Write(ref _later, 0); Deliver(); }), TaskScheduler.Default);
    }

    void Deliver()
    {
        var taken = Take();
        if (taken.Count > 0) _deliver(taken);
    }

    public IReadOnlyList<(AgentEvent Event, long Read)> Take()
    {
        var list = new List<(AgentEvent Event, long Read)>();
        StringBuilder? run = null;
        AssistantDelta? first = null;
        long firstRead = 0;
        void Flush()
        {
            if (first is null) return;
            list.Add((first with { Text = run!.ToString() }, firstRead));
            first = null;
            run = null;
        }
        while (_queue.TryDequeue(out var item))
        {
            if (item.Event is AssistantDelta d)
            {
                if (first is not null && (first.MessageId != d.MessageId || first.Index != d.Index)) Flush();
                if (first is null) { first = d; firstRead = item.Read; run = new StringBuilder(); }
                run!.Append(d.Text);
                continue;
            }
            Flush();
            list.Add(item);
        }
        Flush();
        return list;
    }
}
