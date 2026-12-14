namespace Darg.Core.Platform.Adapters;

/// <summary>The real <see cref="IEnvironment"/>: this process's own environment. The only code that calls
/// <c>System.Environment</c> for these (WOR-0498).</summary>
public sealed class SystemEnvironment : IEnvironment
{
    public string? Variable(string name) => Environment.GetEnvironmentVariable(name);
    public string AppDataFolder => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public string UserProfileFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string MachineName => Environment.MachineName;
    public int ProcessId => Environment.ProcessId;
    public string? ProcessPath => Environment.ProcessPath;
    public int ExitCode => Environment.ExitCode;
    public void Exit(int code) => Environment.Exit(code);
}
