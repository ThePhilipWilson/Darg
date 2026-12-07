namespace Darg.Core;

/// <summary>Writes a file once per burst of changes, from one thread (WOR-0326): <see cref="Ask"/> says something changed,
/// and the write runs on a pool thread <see cref="Quiet"/> after the first ask of a burst, taking in every ask made
/// meanwhile; an ask made while it writes makes one more write after it. Never two writes at once, so the write itself
/// needs no lock against another of its own. Ten agents ending their turns together used to rewrite running-agents.json
/// five times each, and usage.json from each agent's reader thread at once.</summary>
public sealed class BurstWriter(Action write, TimeSpan? quiet = null)
{
    /// <summary>How long a burst gathers before it is written: short, so a crash loses at most this much.</summary>
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromMilliseconds(250);

    readonly Action _write = write;
    readonly object _gate = new();
    bool _asked, _running;
    TaskCompletionSource _now = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task _loop = Task.CompletedTask;
    int _writes;

    public TimeSpan Quiet { get; } = quiet ?? DefaultQuiet;
    /// <summary>How many times the write has run.</summary>
    public int Writes => Volatile.Read(ref _writes);

    /// <summary>Waits until the write has run at least <paramref name="count"/> times; false if <paramref name="timeout"/>
    /// passed first. Returns the moment the write lands (WOR-0377): the loop runs on the pool, and with other suites
    /// beside the Core tests it waited 10 to 44 s for a pool thread to start, so a test waits on the write, not a guess.</summary>
    public bool WaitForWrites(int count, TimeSpan timeout)
    {
        var until = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            while (_writes < count)
            {
                var left = until - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.Wait(_gate, (int)Math.Min(left, int.MaxValue));
            }
            return true;
        }
    }

    /// <summary>Something changed: write it with whatever else changes in the next <see cref="Quiet"/>.</summary>
    public void Ask()
    {
        lock (_gate)
        {
            _asked = true;
            if (_running) return;
            _running = true;
            _now = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _loop = Task.Run(Loop);
        }
    }

    /// <summary>Write what has been asked for now, without waiting out the quiet time, and wait for it (closing, tests).</summary>
    public void Flush(TimeSpan? timeout = null)
    {
        Task loop;
        lock (_gate)
        {
            if (!_running) return;
            _now.TrySetResult(); // stays set until the loop ends, so asks made during the flush are written at once too
            loop = _loop;
        }
        try { loop.Wait(timeout ?? TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
    }

    async Task Loop()
    {
        while (true)
        {
            Task now;
            lock (_gate) now = _now.Task;
            await Task.WhenAny(Task.Delay(Quiet), now).ConfigureAwait(false);
            lock (_gate)
            {
                if (!_asked) { _running = false; return; }
                _asked = false;
            }
            try { _write(); }
            catch (Exception) { /* the writer says what it can't write; one failing must not stop every later write */ }
            lock (_gate)
            {
                Interlocked.Increment(ref _writes);
                Monitor.PulseAll(_gate);
            }
        }
    }
}
