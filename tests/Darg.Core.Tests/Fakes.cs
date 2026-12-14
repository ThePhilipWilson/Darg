namespace Darg.Core.Tests;

/// <summary>An <see cref="IShellOpen"/> that opens nothing and remembers what it was asked to (WOR-0496).</summary>
public sealed class FakeShellOpen : IShellOpen
{
    readonly List<string> _opened = [];
    /// <summary>What the next opens answer; false to play a machine that can't.</summary>
    public bool Succeeds { get; set; } = true;
    public IReadOnlyList<string> Opened { get { lock (_opened) return [.. _opened]; } }

    public bool Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        lock (_opened) _opened.Add(target);
        return Succeeds;
    }
}

/// <summary>An <see cref="IProcessStarter"/> that starts nothing and remembers each spec (WOR-0496).</summary>
public sealed class FakeProcessStarter : IProcessStarter
{
    readonly List<ProcessSpec> _launched = [];
    public bool Succeeds { get; set; } = true;
    public IReadOnlyList<ProcessSpec> Launched { get { lock (_launched) return [.. _launched]; } }

    public bool Launch(ProcessSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Program)) return false;
        lock (_launched) _launched.Add(spec);
        return Succeeds;
    }

    readonly List<FakeRunningProcess> _started = [];
    /// <summary>Every program followed with <see cref="Start"/>, in order.</summary>
    public IReadOnlyList<FakeRunningProcess> Started { get { lock (_started) return [.. _started]; } }
    /// <summary>Plays the program: called with each new process before <see cref="Start"/> returns (say its lines, end it).</summary>
    public Action<FakeRunningProcess>? Script { get; set; }
    /// <summary>When set, the next starts fail with this, as a program that isn't there does.</summary>
    public Exception? StartFails { get; set; }
    /// <summary>Programs running by id, for <see cref="NameOf"/>.</summary>
    public Dictionary<int, string> Running { get; } = [];

    public IRunningProcess Start(ProcessSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Program)) throw new InvalidOperationException("No program to start.");
        if (StartFails is { } fail) throw fail;
        var p = new FakeRunningProcess(spec);
        lock (_started) _started.Add(p);
        lock (Running) Running[p.Id] = spec.Program;
        Script?.Invoke(p);
        return p;
    }

    public string? NameOf(int pid) { lock (Running) return Running.GetValueOrDefault(pid); }
}

/// <summary>A followed program that runs nowhere: the test says its lines (<see cref="Say"/>) and ends it (<see cref="Exit"/>).</summary>
public sealed class FakeRunningProcess : IRunningProcess
{
    static int _ids = 40000;
    readonly QueueReader _out = new(), _err = new();
    readonly StringWriter _in = new();
    readonly ManualResetEventSlim _done = new();
    readonly object _gate = new();
    Action<int>? _exited;
    bool _raised;

    public FakeRunningProcess(ProcessSpec spec) { Spec = spec; Id = Interlocked.Increment(ref _ids); }

    public ProcessSpec Spec { get; }
    public int Id { get; }
    public bool HasExited => _done.IsSet;
    public int ExitCode { get; private set; }
    /// <summary>Kill was called (with whether for the whole tree), and whether the tree was ended through <see cref="EndWithTree"/>.</summary>
    public bool Killed { get; private set; }
    public bool KilledTree { get; private set; }
    public bool TreeEnded { get; private set; }
    public bool Disposed { get; private set; }
    /// <summary>What was written to its standard input.</summary>
    public string InputWritten => _in.ToString();

    public TextReader Output => _out;
    public TextReader Error => _err;
    public TextWriter Input => Spec.Stdin ? _in : TextWriter.Null;

    public event Action<int>? Exited
    {
        add
        {
            bool already;
            lock (_gate) { _exited += value; already = _raised; }
            if (already) value?.Invoke(ExitCode);
        }
        remove { lock (_gate) _exited -= value; }
    }

    public void Say(string line) => _out.Add(line);
    public void SayError(string line) => _err.Add(line);

    /// <summary>It ends: both outputs finish, and <see cref="Exited"/> is raised once.</summary>
    public void Exit(int code)
    {
        Action<int>? handlers;
        lock (_gate) { if (_raised) return; _raised = true; ExitCode = code; handlers = _exited; }
        _out.Complete(); _err.Complete();
        _done.Set();
        handlers?.Invoke(code);
    }

    public Task WaitForExitAsync(CancellationToken ct = default) => Task.Run(() => _done.Wait(ct), ct);
    public bool WaitForExit(int milliseconds) => _done.Wait(milliseconds);
    public void Kill(bool entireTree) { Killed = true; KilledTree = entireTree; Exit(-1); }
    public IDisposable EndWithTree() => new Tree(this);
    public void Dispose() => Disposed = true;

    sealed class Tree(FakeRunningProcess owner) : IDisposable
    {
        public void Dispose() { owner.TreeEnded = true; owner.Exit(-1); }
    }

    /// <summary>A reader whose lines are added by the test and which ends when told, as a pipe does.</summary>
    sealed class QueueReader : TextReader
    {
        readonly System.Collections.Concurrent.BlockingCollection<string> _lines = [];
        public void Add(string line) { if (!_lines.IsAddingCompleted) _lines.Add(line); }
        public void Complete() => _lines.CompleteAdding();
        public override string? ReadLine() => _lines.TryTake(out var l, Timeout.Infinite) ? l : null;
        public override string ReadToEnd() { var sb = new System.Text.StringBuilder(); foreach (var l in _lines.GetConsumingEnumerable()) sb.AppendLine(l); return sb.ToString(); }
    }
}
