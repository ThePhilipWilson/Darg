using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Desktop.Tests;

/// <summary>The environment a test's app is given (WOR-0509): the process's own, with this app's instance folder as DARG_HOME
/// and the sandbox's home folder over it, so no test sets DARG_HOME or the home folder process-wide, and two apps open at
/// once each read their own. Anything else (the FAKE_ switches, CLAUDE_PATH, the DARG_ settings a test sets) reads through.</summary>
public sealed class AppEnvironment : IEnvironment
{
    readonly SystemEnvironment _real = new();

    public AppEnvironment(string instanceFolder) { Variables["DARG_HOME"] = instanceFolder; }

    /// <summary>What this app reads instead of the process's own value (null: not set).</summary>
    public Dictionary<string, string?> Variables { get; } = new(StringComparer.Ordinal);

    public string? Variable(string name) => Variables.TryGetValue(name, out var v) ? v : _real.Variable(name);
    public string AppDataFolder => Path.Combine(Sandbox.RunFolder, "_appdata");
    public string UserProfileFolder => Sandbox.UserFolder;
    public string MachineName => _real.MachineName;
    public int ProcessId => _real.ProcessId;
    public string? ProcessPath => _real.ProcessPath;
    public int ExitCode => _real.ExitCode;
    public void Exit(int code) => _real.Exit(code);
}

/// <summary>Services for a test that builds a view model without an app: a fake environment whose DARG_HOME is the folder
/// given, and plenty of disk and a low commit charge (WOR-0509).</summary>
public static class TestServices
{
    public static DesktopSeams In(string instanceFolder)
    {
        var env = new Darg.Core.Tests.FakeEnvironment { UserProfileFolder = Path.Combine(instanceFolder, "_profile") };
        env.Variables["DARG_HOME"] = instanceFolder;
        return new DesktopSeams(new Darg.Core.Tests.FakeShellOpen(), new Darg.Core.Tests.FakeProcessStarter(), new FakeToasts(new List<Notifier.Notification>()), new Darg.Desktop.Adapters.AvaloniaUiThread(), DiskFileStore.Instance, new FakeDictationAudio(), env, new Darg.Core.Tests.FakeMachineReadings(), Darg.Core.Git.Adapters.HubClis.Real);
    }
}
