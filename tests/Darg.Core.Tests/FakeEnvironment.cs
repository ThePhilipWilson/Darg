using Darg.Core;

namespace Darg.Core.Tests;

public sealed class FakeEnvironment : IEnvironment
{
    public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);
    public string AppDataFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-appdata");
    public string UserProfileFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-profile");
    public string LocalAppDataFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-localappdata");
    public string ProgramsFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-programs");
    public string ProgramFilesFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-programfiles");
    public string DesktopFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-desktop");
    public string TempFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-temp");
    public string MachineName { get; set; } = "FAKE-PC";
    public string UserName { get; set; } = "fake-user";
    public string CurrentDirectory { get; set; } = "C:\\fake\\cwd";
    public int ProcessId { get; set; } = 4242;
    public string? ProcessPath { get; set; } = "fake/Darg.Desktop.exe";
    public int ExitCode { get; set; }
    public List<int> Exits { get; } = [];

    public string? Variable(string name) => Variables.GetValueOrDefault(name);
    public void Exit(int code) { Exits.Add(code); ExitCode = code; }
}
