namespace Darg.Core.Agents;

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

public sealed class AgentStartException(string message) : Exception(message);

public interface IAgentProcess : IDisposable
{
    void Start();
    TextReader Output { get; }
    TextReader Error { get; }
    void Write(string text);
    void WriteLine(string line);
    void CloseInput();
    bool HasExited { get; }
    int ExitCode { get; }
    void WaitForExit();
    Task WaitForExitAsync(CancellationToken cancel);
    void Kill();
    IDisposable? WatchLeftovers(Func<string, bool> leftBehind);
}

public interface IAgentLauncher
{
    IAgentProcess Create(AgentLaunch launch);
    string? FindClaude();
    string? ScratchFolder(string name) => null;
}
