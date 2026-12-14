namespace Darg.Core.Platform;

/// <summary>An <see cref="IShellOpen"/> that opens nothing: what a part has until the root gives it the real one.</summary>
public sealed class NoShellOpen : IShellOpen
{
    public static readonly NoShellOpen Instance = new();
    public bool Open(string target) => false;
}

/// <summary>An <see cref="IProcessStarter"/> that starts nothing: what a part has until the root gives it the real one.</summary>
public sealed class NoProcessStarter : IProcessStarter
{
    public bool Launch(ProcessSpec spec) => false;
    public IRunningProcess Start(ProcessSpec spec) => throw new InvalidOperationException("No process starter was given, so nothing can be started.");
    public string? NameOf(int pid) => null;
}
