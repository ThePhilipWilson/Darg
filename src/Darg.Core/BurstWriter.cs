namespace Darg.Core.Platform;

public sealed class BurstWriter(Action write, TimeSpan? quiet = null, TimeProvider? clock = null)
{
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromMilliseconds(250);

    readonly Action _write = write;
    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    long Now => (long)_clock.GetElapsedTime(0).TotalMilliseconds;
    readonly object _writing = new();
    readonly object _gate = new();
    bool _asked, _running, _flushed;
    int _writes;

    public TimeSpan Quiet { get; } = quiet ?? DefaultQuiet;
    public int Writes => Volatile.Read(ref _writes);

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

    void WaitFor(long until)
    {
        using var due = _clock.CreateTimer(_ => { lock (_gate) Monitor.PulseAll(_gate); }, null, TimeSpan.FromMilliseconds(Math.Max(1, until - Now)), Timeout.InfiniteTimeSpan);
        Monitor.Wait(_gate);
    }

    public void Ask()
    {
        lock (_gate)
        {
            _asked = true;
            if (_running) return;
            _running = true;
            _flushed = false;
            new Thread(Loop) { IsBackground = true, Name = "BurstWriter" }.Start();
        }
    }

    public void Flush(TimeSpan? timeout = null)
    {
        if (!Monitor.TryEnter(_writing, timeout ?? TimeSpan.FromSeconds(5))) return;
        try
        {
            lock (_gate)
            {
                _flushed = true;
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
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"BurstWriter: {swallowed.Message}");  }
        lock (_gate)
        {
            Interlocked.Increment(ref _writes);
            Monitor.PulseAll(_gate);
        }
    }
}
