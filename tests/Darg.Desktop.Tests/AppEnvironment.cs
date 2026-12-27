using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Desktop.Tests;

public sealed class AppEnvironment : IEnvironment
{
    readonly SystemEnvironment _real = new();

    public AppEnvironment(string instanceFolder) { Variables["DARG_HOME"] = instanceFolder; }

    public Dictionary<string, string?> Variables { get; } = new(StringComparer.Ordinal);

    public string? Variable(string name) => Variables.TryGetValue(name, out var v) ? v : _real.Variable(name);
    public string AppDataFolder => Path.Combine(Sandbox.RunFolder, "_appdata");
    public string UserProfileFolder => Sandbox.UserFolder;
    public string LocalAppDataFolder => Path.Combine(Sandbox.RunFolder, "_localappdata");
    public string ProgramFilesFolder => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public string ProgramsFolder => Path.Combine(Sandbox.RunFolder, "_programs");
    public string DesktopFolder => Path.Combine(Sandbox.RunFolder, "_desktop");
    public string TempFolder => Path.Combine(Sandbox.RunFolder, "_temp");
    public string MachineName => _real.MachineName;
    public string UserName => _real.UserName;
    public string CurrentDirectory => _real.CurrentDirectory;
    public int ProcessId => _real.ProcessId;
    public string? ProcessPath => _real.ProcessPath;
    public int ExitCode => _real.ExitCode;
    public void Exit(int code) => _real.Exit(code);
}

public static class TestServices
{
    public static DesktopSeams In(string instanceFolder)
    {
        var env = new Darg.Core.Tests.FakeEnvironment { UserProfileFolder = Path.Combine(instanceFolder, "_profile") };
        env.Variables["DARG_HOME"] = instanceFolder;
        return new DesktopSeams(new Darg.Core.Tests.FakeShellOpen(), new Darg.Core.Tests.FakeProcessStarter(), new FakeToasts(new List<Notifier.Notification>()), new Darg.Desktop.Adapters.AvaloniaUiThread(), DiskFileStore.Instance, new FakeDictationAudio(), env, new Darg.Core.Tests.FakeMachineReadings(), Darg.Core.Git.Adapters.HubClis.Real);
    }
}
