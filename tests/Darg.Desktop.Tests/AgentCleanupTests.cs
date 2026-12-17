using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Agents.Adapters;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AgentCleanupTests
{
    sealed class AlsoLeftBehind(IAgentLauncher inner, string name) : IAgentLauncher
    {
        public IAgentProcess Create(AgentLaunch launch) => new Wrapped(inner.Create(launch), name);
        public string? FindClaude() => inner.FindClaude();
        public string? ScratchFolder(string folder) => inner.ScratchFolder(folder);

        sealed class Wrapped(IAgentProcess p, string name) : IAgentProcess
        {
            public void Start() => p.Start();
            public TextReader Output => p.Output;
            public TextReader Error => p.Error;
            public void Write(string text) => p.Write(text);
            public void WriteLine(string line) => p.WriteLine(line);
            public void CloseInput() => p.CloseInput();
            public bool HasExited => p.HasExited;
            public int ExitCode => p.ExitCode;
            public void WaitForExit() => p.WaitForExit();
            public Task WaitForExitAsync(CancellationToken cancel) => p.WaitForExitAsync(cancel);
            public void Kill() => p.Kill();
            public IDisposable? WatchLeftovers(Func<string, bool> leftBehind) =>
                p.WatchLeftovers(n => leftBehind(n) || n.Equals(name, StringComparison.OrdinalIgnoreCase));
            public void Dispose() => p.Dispose();
        }
    }

    static int? ReadPid(string file)
    {
        try { return File.Exists(file) && int.TryParse(File.ReadAllText(file).Trim(), out var id) ? id : null; }
        catch (IOException) { return null; }
    }

    [AvaloniaFact]
    public async Task What_an_agent_left_running_ends_when_its_session_is_closed()
    {
        using var app = DargApp.Make();
        var pidFile = Path.Combine(app.Folder, "spawned.pid");
        Process? left = null;
        try
        {
            await app.Start();
            app.Main.AgentLauncher = new AlsoLeftBehind(AgentLaunchers.Real, "powershell.exe");
            await app.Api("start-agent", new { project = "proj", prompt = $"start the emulator and leave it up FAKE_SPAWN {pidFile}" });
            var agent = app.Agents.Agents.Single();
            int? pid = null;
            await app.Until(() => (pid = ReadPid(pidFile)) is not null, "the agent to leave a process running");
            left = Process.GetProcessById(pid!.Value);
            await app.Until(() => agent.State == AgentState.Idle, "the agent's turn to end");
            await DargApp.Settle(500);
            Assert.False(left.HasExited);

            await app.Api("close-agents", new { ids = agent.Id });

            await app.Until(() => left.HasExited, "the process the agent left to end with its session", seconds: 15);
            Assert.Equal("", app.Crashes());
        }
        finally
        {
            try { if (left is { HasExited: false }) left.Kill(); } catch (Exception) { }
        }
    }
}
