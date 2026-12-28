using Darg.Core.Git;

namespace Darg.Core.Tests;

public sealed class RecordingGit(IGit inner) : IGit
{
    readonly object _gate = new();
    readonly List<string[]> _started = [];

    public IReadOnlyList<string[]> Started { get { lock (_gate) return [.. _started]; } }

    public bool IsRepo(string root) => inner.IsRepo(root);

    public GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
        lock (_gate) _started.Add([.. args]);
        return inner.Run(dir, args, timeout, env, input);
    }
}
