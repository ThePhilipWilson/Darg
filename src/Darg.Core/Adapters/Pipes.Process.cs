using System.Diagnostics;

namespace Darg.Core.Platform;

public static partial class Pipes
{
    /// <summary>A process's stdout and stderr, each read whole on a thread of its own: what a run-and-wait call wants.</summary>
    public static (Task<string> Output, Task<string> Error) ReadBoth(Process p, string name) =>
        (ReadToEnd(p.StandardOutput, name + " out"), ReadToEnd(p.StandardError, name + " err"));
}
