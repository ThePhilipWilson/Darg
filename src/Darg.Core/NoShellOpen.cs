namespace Darg.Core.Platform;

public sealed class NoShellOpen : IShellOpen
{
    public static readonly NoShellOpen Instance = new();
    public bool Open(string target) => false;
}

public sealed class NoProcessStarter : IProcessStarter
{
    public bool Launch(ProcessSpec spec) => false;
    public IRunningProcess Start(ProcessSpec spec) => throw new InvalidOperationException("No process starter was given, so nothing can be started.");
    public string? NameOf(int pid) => null;
    public IReadOnlyList<string> PathsOf(string name, int exceptPid) => [];
}
