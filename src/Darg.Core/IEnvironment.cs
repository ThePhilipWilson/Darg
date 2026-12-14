namespace Darg.Core.Platform;

/// <summary>What Darg reads of the process and the machine it runs on (WOR-0498): environment variables, the OS's
/// special folders, the machine's name, the process's id and path, and ending the process. A feature takes one instead of
/// calling <c>System.Environment</c>, so a test gives it a fake and never touches (or clears) the real variables.</summary>
public interface IEnvironment
{
    /// <summary>A variable's value, or null when it isn't set.</summary>
    string? Variable(string name);

    /// <summary>The per-user application data folder (%APPDATA% on Windows).</summary>
    string AppDataFolder { get; }

    /// <summary>The user's profile folder (the home folder).</summary>
    string UserProfileFolder { get; }

    string MachineName { get; }

    int ProcessId { get; }

    /// <summary>The running program's path, or null when the OS doesn't say.</summary>
    string? ProcessPath { get; }

    /// <summary>The exit code the process will end with.</summary>
    int ExitCode { get; }

    /// <summary>Ends the process with this exit code.</summary>
    void Exit(int code);
}
