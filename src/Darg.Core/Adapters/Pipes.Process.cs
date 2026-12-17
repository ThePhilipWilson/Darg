using System.Diagnostics;

namespace Darg.Core.Platform;

public static partial class Pipes
{
    public static (Task<string> Output, Task<string> Error) ReadBoth(Process p, string name) =>
        (ReadToEnd(p.StandardOutput, name + " out"), ReadToEnd(p.StandardError, name + " err"));
}
