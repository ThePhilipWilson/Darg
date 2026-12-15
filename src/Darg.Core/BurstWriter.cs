namespace Darg.Core.Platform;

/// <summary>Writes a file once per burst of changes, from one thread at a time (WOR-0326): <see cref="Ask"/> says something
/// changed, and the write runs on a thread of its own <see cref="Quiet"/> after the first ask of a burst, taking in every ask made
/// meanwhile; an ask made while it writes makes one more write after it. Never two writes at once, so the write itself
/// needs no lock against another of its own. Ten agents ending their turns together used to rewrite running-agents.json
/// five times each, and usage.json from each agent's reader thread at once.</summary>
public sealed class BurstWriter(Action write, TimeSpan? quiet = null, TimeProvider? clock = null)
{
    /// <summary>How long a burst gathers before it is written: short, so a crash loses at most this much.</summary>
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromMilliseconds(250);

    readonly Action _write = write;
    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    long Now => (long)_clock.GetElapsedTime(0).TotalMilliseconds;
    /// <summary>Held for each write, so the loop's and a <see cref="Flush"/>'s never overlap. Taken before <see cref="_gate"/>.</summary>
    readonly object _writing = new();
    readonly object _gate = new();
    /// <summary><see cref="_flushed"/>: a Flush has been asked during this loop, so it waits out no more quiet time.</summary>
    bool _asked, _running, _flushed;
    int _writes;

    public TimeSpan Quiet { get; } = quiet ?? DefaultQuiet;
    /// <summary>How many times the write has run.</summary>
    public int Writes => Volatile.Read(ref _writes);

    /// <summary>Waits until the write has run at least <paramref name="count"/> times; false if <paramref name="timeout"/>
    /// passed first. Returns the moment the write lands (WOR-0377): with other suites beside the Core tests the loop waited
    /// 10 to 44 s for a pool thread to start, so a test waits on the write, not a guess.</summary>
    public bool WaitForWrites(int count, TimeSpan timeout)
    {
        var until = Now + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            while (_writes < count)
            {
                if (until - Now <= 0) return false;
                WaitFor(until);
            }
            return true;
        }
    }

    /// <summary>Waits until the loop of the last burst has ended (it ends once a flush or its quiet time finds nothing asked).
    /// WOR-0445: a loop woken by a Flush ends a moment later on its own thread; a change made in that moment is written by it,
    /// apart from the burst the caller meant to put it in.</summary>
    public bool WaitSettled(TimeSpan timeout)
    {
        var until = Now + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            while (_running)
            {
                if (until - Now <= 0) return false;
                WaitFor(until);
            }
            return true;
        }
    }

    /// <summary>Waits on <see cref="_gate"/> (held by the caller) for a pulse or until the clock reaches <paramref name="until"
    /// (ms): the deadline is a timer of the clock, not Monitor's own timeout, so a fake clock moves it on. Callers loop.</summary>
    void WaitFor(long until)
    {
        using var due = _clock.CreateTimer(_ => { lock (_gate) Monitor.PulseAll(_gate); }, null, TimeSpan.FromMilliseconds(Math.Max(1, until - Now)), Timeout.InfiniteTimeSpan);
        Monitor.Wait(_gate);
    }

    /// <summary>Something changed: write it with whatever else changes in the next <see cref="Quiet"/>.</summary>
    public void Ask()
    {
        lock (_gate)
        {
            _asked = true;
            if (_running) return;
            _running = true;
            _flushed = false;
            // WOR-0379: a thread of its own for the burst, not the pool. With a full suite beside another the pool gave the
            // loop a thread 10 s and more late (the app's pool fills the same way, WOR-0331), so a burst, or a write tried
            // again, landed long after it was asked for. One thread per burst, a few a minute, costs next to nothing.
            new Thread(Loop) { IsBackground = true, Name = "BurstWriter" }.Start();
        }
    }

    /// <summary>Write what has been asked for now, on the caller's thread, and return once it is written (closing, tests).
    /// WOR-0379: it used to wake the pool loop and wait up to 5 s for it, and on a loaded machine (a full test run beside
    /// another) the pool ran it later than that, so a test read the file before anything was in it. Now it needs no pool
    /// thread: it waits only for a write already under way, then writes whatever is still asked for itself.
    /// <paramref name="timeout"/> bounds that wait for a write under way.</summary>
    public void Flush(TimeSpan? timeout = null)
    {
        if (!Monitor.TryEnter(_writing, timeout ?? TimeSpan.FromSeconds(5))) return;
        try
        {
            lock (_gate)
            {
                _flushed = true; // the loop needn't wait out its quiet time: it will find nothing asked and end
                Monitor.PulseAll(_gate);
                if (!_asked) return;
                _asked = false;
            }
            WriteOnce();
        }
        finally { Monitor.Exit(_writing); }
    }

    void Loop()
    {
        while (true)
        {
            lock (_gate)
            {
                var until = Now + (long)Quiet.TotalMilliseconds;
                while (!_flushed && until - Now > 0) WaitFor(until);
            }
            lock (_writing)
            {
                lock (_gate)
                {
                    if (!_asked) { _running = false; Monitor.PulseAll(_gate); return; }
                    _asked = false;
                }
                WriteOnce();
            }
        }
    }

    void WriteOnce()
    {
        try { _write(); }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"BurstWriter: {swallowed.Message}"); /* the writer says what it can't write; one failing must not stop every later write */ }
        lock (_gate)
        {
            Interlocked.Increment(ref _writes);
            Monitor.PulseAll(_gate); // wakes WaitForWrites (a loop waiting out its quiet time just looks again)
        }
    }
}
