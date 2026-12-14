namespace Darg.Core.Platform;

/// <summary>An <see cref="IShellOpen"/> that opens nothing: what a part has until the root gives it the real one.</summary>
public sealed class NoShellOpen : IShellOpen
{
    public static readonly NoShellOpen Instance = new();
    public bool Open(string target) => false;
}
