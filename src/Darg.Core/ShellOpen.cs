namespace Darg.Core.Platform;

/// <summary>What a person's click on a file, folder or link asks of the machine: open it the way the desktop
/// would (the default app, the browser, Explorer). Owned by every feature that has an "Open" button; the one real
/// adapter is <see cref="Adapters.SystemShellOpen"/>, tests use a fake that records what was asked (WOR-0496).</summary>
public interface IShellOpen
{
    /// <summary>Open <paramref name="target"/> (a path or a URL). False when it is empty or the machine couldn't;
    /// never throws.</summary>
    bool Open(string target);
}

/// <summary>A program to start and what to start it with: the one description <see cref="IProcessStarter"/> takes, so no
/// feature builds a <c>ProcessStartInfo</c> itself. <paramref name="Env"/> sets variables for the child (a null value
/// removes one); <paramref name="Stdin"/> gives a followed child a standard input to write (else none, so a program that
/// reads keys gets no console); <paramref name="OutputEncoding"/> is how a followed child's output is read (UTF-8 when null).</summary>
public sealed record ProcessSpec(string Program, IReadOnlyList<string>? Args = null, string? RawArgs = null, bool Hidden = false,
    string? WorkingFolder = null, IReadOnlyDictionary<string, string?>? Env = null, bool Stdin = false, System.Text.Encoding? OutputEncoding = null);

/// <summary>A program Darg started and follows: its output as it comes, whether and how it ended, and the means to end it.
/// Owned by whichever feature follows a child (the dev server, a plugin's command, the update build, the shell listing).</summary>
public interface IRunningProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    /// <summary>Raised once when it ends, with the exit code; a handler added after it ended is called at once.</summary>
    event Action<int>? Exited;
    /// <summary>Standard output and error, to be read on threads of their own (<see cref="Pipes"/>).</summary>
    TextReader Output { get; }
    TextReader Error { get; }
    /// <summary>Standard input when the spec asked for one, else a writer that discards.</summary>
    TextWriter Input { get; }
    Task WaitForExitAsync(CancellationToken ct = default);
    /// <summary>True when it ended within <paramref name="milliseconds"/>.</summary>
    bool WaitForExit(int milliseconds);
    /// <summary>End it (and what it started when <paramref name="entireTree"/>); never throws.</summary>
    void Kill(bool entireTree);
    /// <summary>Tie it and everything it starts to Darg (they end with it); disposing the answer ends the whole tree now.</summary>
    IDisposable EndWithTree();
}

/// <summary>Starting programs: launched and left (a tool's own program, the claude-draw daemon, the update helper) or
/// started and followed (<see cref="IRunningProcess"/>). The one real adapter is <see cref="Adapters.SystemProcessStarter"/>.</summary>
public interface IProcessStarter
{
    /// <summary>Start it and let it go. False when it couldn't be started; never throws.</summary>
    bool Launch(ProcessSpec spec);

    /// <summary>Start it and follow it, its output redirected. Throws <see cref="InvalidOperationException"/> or
    /// <see cref="System.ComponentModel.Win32Exception"/> when it can't be started (no such program).</summary>
    IRunningProcess Start(ProcessSpec spec);

    /// <summary>The name of the program running as process <paramref name="pid"/>, or null when there is none.</summary>
    string? NameOf(int pid);
}
