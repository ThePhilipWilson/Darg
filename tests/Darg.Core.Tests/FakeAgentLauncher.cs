using System.Collections.Concurrent;
using Darg.Core;

namespace Darg.Core.Tests;

public sealed class FakeAgentLauncher : IAgentLauncher
{
    public const string Echo = "fake-echo";
    public const string Missing = "fake-missing";

    readonly Lock _lock = new();
    readonly List<FakeAgentProcess> _made = [];
    public string? Claude { get; set; } = "fake-claude";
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
    public IReadOnlyList<string> Written { get { lock (_lock) return [.. _written]; } }
    public bool Started => _started;
    public bool InputClosed => _inputClosed;
    public Func<string, IEnumerable<string>>? Replies { get; set; }
    public int? ExitOnClose { get; set; }
    public Action<FakeAgentProcess, string>? OnLine { get; set; }
    public Action<FakeAgentProcess>? OnInputClosed { get; set; }

    public void Start()
    {
        if (Launch.FileName == FakeAgentLauncher.Missing) throw new AgentStartException("The system cannot find the file specified.");
        _started = true;
    }

    public TextReader Output => _out;
    public TextReader Error => _err;

    public void Say(string line) => _out.Add(line);
    public void SayError(string line) => _err.Add(line);
    public void Exit(int code)
    {
        lock (_lock) { if (_exited.IsSet) return; _exitCode = code; }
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

        public override void Close() => _q.CompleteAdding();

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