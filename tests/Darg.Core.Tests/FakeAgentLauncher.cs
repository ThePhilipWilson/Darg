using System.Collections.Concurrent;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0492: <see cref="IAgentLauncher"/> with no process. Each process it makes is a <see cref="FakeAgentProcess"/>
/// the test drives: <see cref="FakeAgentProcess.Say"/> is a line on stdout, <see cref="FakeAgentProcess.Written"/> what was
/// written to stdin. <see cref="AgentProcessContract"/> runs the same cases on this and on the real adapter, so it can't drift.</summary>
public sealed class FakeAgentLauncher : IAgentLauncher
{
    public const string Echo = "fake-echo";
    public const string Missing = "fake-missing";

    readonly Lock _lock = new();
    readonly List<FakeAgentProcess> _made = [];
    /// <summary>Where claude is; null: not installed.</summary>
    public string? Claude { get; set; } = "fake-claude";
    /// <summary>Told as each process is made, before it starts: a test scripts its replies here.</summary>
    public Action<FakeAgentProcess>? OnCreate { get; set; }
    public IReadOnlyList<FakeAgentProcess> Made { get { lock (_lock) return [.. _made]; } }

    public string? FindClaude() => Claude;

    public IAgentProcess Create(AgentLaunch launch)
    {
        var p = new FakeAgentProcess(launch);
        lock (_lock) _made.Add(p);
        OnCreate?.Invoke(p);
        return p;
    }
}

public sealed class FakeAgentProcess(AgentLaunch launch) : IAgentProcess
{
    readonly Lines _out = new(), _err = new();
    readonly ManualResetEventSlim _exited = new();
    readonly Lock _lock = new();
    readonly List<string> _written = [];
    bool _started, _inputClosed, _disposed;
    int _exitCode;

    public AgentLaunch Launch { get; } = launch;
    /// <summary>What was written to stdin, a line each (a <see cref="Write"/> without a newline is kept as it came).</summary>
    public IReadOnlyList<string> Written { get { lock (_lock) return [.. _written]; } }
    public bool Started => _started;
    public bool InputClosed => _inputClosed;
    /// <summary>Reply to each line written: the lines it says back.</summary>
    public Func<string, IEnumerable<string>>? Replies { get; set; }
    /// <summary>What happens when stdin closes: <c>true</c> (the default) exits it with <see cref="ExitOnClose"/>.</summary>
    public int? ExitOnClose { get; set; }
    public Action<FakeAgentProcess, string>? OnLine { get; set; }
    /// <summary>Told when stdin is closed, before <see cref="ExitOnClose"/> is applied.</summary>
    public Action<FakeAgentProcess>? OnInputClosed { get; set; }

    public void Start()
    {
        if (Launch.FileName == FakeAgentLauncher.Missing) throw new AgentStartException("The system cannot find the file specified.");
        _started = true;
    }

    public TextReader Output => _out;
    public TextReader Error => _err;

    /// <summary>The process says a line on stdout.</summary>
    public void Say(string line) => _out.Add(line);
    public void SayError(string line) => _err.Add(line);
    /// <summary>The process ends: its pipes close and <see cref="WaitForExit"/> returns.</summary>
    public void Exit(int code)
    {
        lock (_lock) { if (_exited.IsSet) return; _exitCode = code; }
        // what was said is read before the pipes close, as a child's is: a reader that has started gets every line first
        _out.WaitHandled(); _err.WaitHandled();
        _out.Close(); _err.Close();
        _exited.Set();
    }

    void CheckWritable()
    {
        if (!_started) throw new InvalidOperationException("not started");
        if (_disposed || _inputClosed) throw new ObjectDisposedException("stdin");
        if (_exited.IsSet) throw new IOException("the pipe has ended");
    }

    public void Write(string text) { lock (_lock) { CheckWritable(); _written.Add(text); } }

    public void WriteLine(string line)
    {
        lock (_lock) { CheckWritable(); _written.Add(line); }
        OnLine?.Invoke(this, line);
        if (Replies is { } r) foreach (var s in r(line)) Say(s);
    }

    public void CloseInput()
    {
        if (!_started) throw new InvalidOperationException("not started");
        _inputClosed = true;
        OnInputClosed?.Invoke(this);
        if (ExitOnClose is { } code) { SayError("bye"); Exit(code); }
    }

    public bool HasExited => _exited.IsSet;
    public int ExitCode => _exited.IsSet ? _exitCode : throw new InvalidOperationException("still running");
    public void WaitForExit() => _exited.Wait();
    public Task WaitForExitAsync(CancellationToken cancel) => Task.Run(() => _exited.Wait(cancel), cancel);
    public void Kill() => Exit(-1);
    public bool Watched { get; private set; }
    public IDisposable? WatchLeftovers(Func<string, bool> leftBehind) { Watched = true; return null; }
    public void Dispose() => _disposed = true;

    /// <summary>A pipe's reader: ReadLine blocks until a line comes and gives null once it is closed, as a child's stdout does.
    /// <see cref="WaitHandled"/> waits until the reader has finished with every line (it is back in ReadLine), so an exit
    /// that follows a line never overtakes it.</summary>
    sealed class Lines : TextReader
    {
        readonly BlockingCollection<string> _q = new();
        readonly object _gate = new();
        int _added, _taken, _handled;
        bool _reading;

        public void Add(string l)
        {
            try { lock (_gate) { _q.Add(l); _added++; } } catch (InvalidOperationException) { }
        }

        public void Close() => _q.CompleteAdding();

        public void WaitHandled()
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            lock (_gate)
                while (_reading && _handled < _added && DateTime.UtcNow < until) Monitor.Wait(_gate, 50);
        }

        public override string? ReadLine()
        {
            lock (_gate) { _reading = true; _handled = _taken; Monitor.PulseAll(_gate); }
            if (!_q.TryTake(out var l, Timeout.Infinite)) { lock (_gate) { _handled = _taken; Monitor.PulseAll(_gate); } return null; }
            lock (_gate) _taken++;
            return l;
        }

        public override string ReadToEnd() { var all = new List<string>(); while (ReadLine() is { } l) all.Add(l); return string.Join("\n", all) + (all.Count > 0 ? "\n" : ""); }
        public override int Peek() => -1;
        public override int Read() => throw new NotSupportedException("read by line");
    }
}