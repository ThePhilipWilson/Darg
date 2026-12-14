namespace Darg.Core.Tests;

/// <summary>An <see cref="IShellOpen"/> that opens nothing and remembers what it was asked to (WOR-0496).</summary>
public sealed class FakeShellOpen : IShellOpen
{
    readonly List<string> _opened = [];
    /// <summary>What the next opens answer; false to play a machine that can't.</summary>
    public bool Succeeds { get; set; } = true;
    public IReadOnlyList<string> Opened { get { lock (_opened) return [.. _opened]; } }

    public bool Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        lock (_opened) _opened.Add(target);
        return Succeeds;
    }
}

/// <summary>An <see cref="IProcessStarter"/> that starts nothing and remembers each spec (WOR-0496).</summary>
public sealed class FakeProcessStarter : IProcessStarter
{
    readonly List<ProcessSpec> _launched = [];
    public bool Succeeds { get; set; } = true;
    public IReadOnlyList<ProcessSpec> Launched { get { lock (_launched) return [.. _launched]; } }

    public bool Launch(ProcessSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Program)) return false;
        lock (_launched) _launched.Add(spec);
        return Succeeds;
    }
}
