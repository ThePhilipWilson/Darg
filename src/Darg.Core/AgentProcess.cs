namespace Darg.Core.Agents;

/// <summary>What the claude process is started with (WOR-0492). The feature's own words for a start, so nothing outside
/// the adapter names <c>ProcessStartInfo</c>: the program, where it runs, its arguments and the environment it adds
/// (a null value removes a variable).</summary>
public sealed record AgentLaunch(
    string FileName,
    string? WorkingDirectory,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string?>? Env = null,
    bool OnSharedConsole = false,
    bool NoBuildNodeReuse = false)
{
    public bool HasArg(string arg) => Args.Contains(arg);
}

/// <summary>A process that couldn't be started: the reason, as the person reads it.</summary>
public sealed class AgentStartException(string message) : Exception(message);

/// <summary>One claude process, speaking lines on stdin and stdout (WOR-0492): the part of an agent session that is the
/// outside. <see cref="AgentSession"/> and <see cref="Haiku"/> take it from an <see cref="IAgentLauncher"/>; the real
/// one is Adapters/ProcessAgentLauncher.cs, the in-memory one is the tests' <c>FakeAgentLauncher</c>, and
/// <c>AgentProcessContract</c> runs the same cases on both.
/// Reads and writes may throw <see cref="IOException"/>, <see cref="ObjectDisposedException"/> or
/// <see cref="InvalidOperationException"/> once the process has gone.</summary>
public interface IAgentProcess : IDisposable
{
    /// <summary>Start it. Throws <see cref="AgentStartException"/> when it can't be.</summary>
    void Start();
    /// <summary>Its stdout. Reading blocks until a line comes, and gives null once the process has closed it.</summary>
    TextReader Output { get; }
    /// <summary>Its stderr, as <see cref="Output"/>.</summary>
    TextReader Error { get; }
    /// <summary>Text to its stdin, flushed at once.</summary>
    void Write(string text);
    /// <summary>A line to its stdin, flushed at once.</summary>
    void WriteLine(string line);
    /// <summary>Close its stdin: the end of what it is told.</summary>
    void CloseInput();
    bool HasExited { get; }
    /// <summary>Only once <see cref="HasExited"/>.</summary>
    int ExitCode { get; }
    void WaitForExit();
    Task WaitForExitAsync(CancellationToken cancel);
    /// <summary>End it and whatever it started. Quiet when it has already gone.</summary>
    void Kill();
    /// <summary>Watch what it starts so those of them <paramref name="leftBehind"/> names end with the returned handle
    /// (WOR-0170); null when nothing can be watched.</summary>
    IDisposable? WatchLeftovers(Func<string, bool> leftBehind);
}

/// <summary>Makes <see cref="IAgentProcess"/>es, and says where claude is.</summary>
public interface IAgentLauncher
{
    /// <summary>A process for <paramref name="launch"/>, not yet started.</summary>
    IAgentProcess Create(AgentLaunch launch);
    /// <summary>The claude executable: CLAUDE_PATH, else claude on PATH, else ~/.local/bin/claude; null when not found.</summary>
    string? FindClaude();
    /// <summary>An empty folder of this name in the machine's temp folder, made if missing (WOR-0524: Haiku's, so the file system call is the adapter's); null when it can't be made. A launcher with no disk says null.</summary>
    string? ScratchFolder(string name) => null;
}
