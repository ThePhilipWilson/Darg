namespace Darg.Core.Platform;

public interface IEnvironment
{
    string? Variable(string name);

    string AppDataFolder { get; }

    string UserProfileFolder { get; }

    string LocalAppDataFolder { get; }

    string ProgramsFolder { get; }

    string ProgramFilesFolder { get; }

    string DesktopFolder { get; }

    string TempFolder { get; }

    string MachineName { get; }

    string UserName { get; }

    string CurrentDirectory { get; }

    int ProcessId { get; }

    string? ProcessPath { get; }

    int ExitCode { get; }

    void Exit(int code);
}
