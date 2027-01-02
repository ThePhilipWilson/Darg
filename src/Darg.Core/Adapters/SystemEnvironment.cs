namespace Darg.Core.Platform.Adapters;

public sealed class SystemEnvironment : IEnvironment
{
    public string? Variable(string name) => Environment.GetEnvironmentVariable(name);
    public string AppDataFolder => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public string UserProfileFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string LocalAppDataFolder => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public string ProgramsFolder => Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public string ProgramFilesFolder => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S5443")]
    public string TempFolder => Path.GetTempPath();
    public string MachineName => Environment.MachineName;
    public string UserName => Environment.UserName;
    public string CurrentDirectory => Environment.CurrentDirectory;
    public int ProcessId => Environment.ProcessId;
    public string? ProcessPath => Environment.ProcessPath;
    public int ExitCode => Environment.ExitCode;
    public void Exit(int code) => Environment.Exit(code);
}
