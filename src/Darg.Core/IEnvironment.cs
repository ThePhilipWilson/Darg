namespace Darg.Core.Platform;

public interface IEnvironment
{
    string? Variable(string name);

    string AppDataFolder { get; }

    string UserProfileFolder { get; }

    string MachineName { get; }

    int ProcessId { get; }

    string? ProcessPath { get; }

    int ExitCode { get; }

    void Exit(int code);
}
