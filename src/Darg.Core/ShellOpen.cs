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
/// feature builds a <c>ProcessStartInfo</c> itself.</summary>
public sealed record ProcessSpec(string Program, IReadOnlyList<string>? Args = null, string? RawArgs = null, bool Hidden = false, string? WorkingFolder = null);

/// <summary>Starting a program that isn't a child Darg waits on: it is launched and left (a tool's own program, the
/// claude-draw daemon, the update helper). The one real adapter is <see cref="Adapters.SystemProcessStarter"/>.</summary>
public interface IProcessStarter
{
    /// <summary>Start it and let it go. False when it couldn't be started; never throws.</summary>
    bool Launch(ProcessSpec spec);
}
