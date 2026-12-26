namespace Darg.Core.Platform;

public interface IShellOpen
{
    bool Open(string target);
}

public sealed record ProcessSpec(string Program, IReadOnlyList<string>? Args = null, string? RawArgs = null, bool Hidden = false,
    string? WorkingFolder = null, IReadOnlyDictionary<string, string?>? Env = null, bool Stdin = false, System.Text.Encoding? OutputEncoding = null);

public interface IRunningProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    event Action<int>? Exited;
    TextReader Output { get; }
    TextReader Error { get; }
    TextWriter Input { get; }
    Task WaitForExitAsync(CancellationToken ct = default);
    bool WaitForExit(int milliseconds);
    void Kill(bool entireTree);
    IDisposable EndWithTree();
}

public interface IProcessStarter
{
    bool Launch(ProcessSpec spec);

    IRunningProcess Start(ProcessSpec spec);

    string? NameOf(int pid);
    IReadOnlyList<string> PathsOf(string name, int exceptPid);
}
