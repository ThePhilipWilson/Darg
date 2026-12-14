using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IEnvironment"/> with no process behind it (WOR-0498): variables in a dictionary, the folders and
/// ids a test sets, and <see cref="Exit"/> recorded rather than ending the test host.</summary>
public sealed class FakeEnvironment : IEnvironment
{
    public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);
    public string AppDataFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-appdata");
    public string UserProfileFolder { get; set; } = Path.Combine(Path.GetTempPath(), "fake-profile");
    public string MachineName { get; set; } = "FAKE-PC";
    public int ProcessId { get; set; } = 4242;
    public string? ProcessPath { get; set; } = "fake/Darg.Desktop.exe";
    public int ExitCode { get; set; }
    /// <summary>The codes <see cref="Exit"/> was asked to end the process with, in order.</summary>
    public List<int> Exits { get; } = [];

    public string? Variable(string name) => Variables.GetValueOrDefault(name);
    public void Exit(int code) { Exits.Add(code); ExitCode = code; }
}
