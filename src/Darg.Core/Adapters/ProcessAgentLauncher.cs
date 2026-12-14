using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Darg.Core.Platform;

namespace Darg.Core.Agents.Adapters;

/// <summary>The one place claude is started (WOR-0492): <see cref="IAgentLauncher"/> over <see cref="Process"/>.</summary>
public sealed class ProcessAgentLauncher : IAgentLauncher
{
    public IAgentProcess Create(AgentLaunch launch)
    {
        var psi = new ProcessStartInfo(launch.FileName)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (launch.WorkingDirectory is { } cwd) psi.WorkingDirectory = cwd;
        foreach (var a in launch.Args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in launch.Env ?? new Dictionary<string, string?>()) psi.Environment[k] = v;
        if (launch.NoBuildNodeReuse) NoBuildNodeReuse(psi);
        if (launch.OnSharedConsole) SharedConsole.Use(psi); // WOR-0327: on Darg's one hidden console, not a conhost of its own
        return new ProcessAgentProcess(psi);
    }

    /// <summary>WOR-0210: an agent's dotnet builds leave MSBuild worker nodes behind (started with /nodeReuse:true, they
    /// outlive the build and its agent: 4 per build, 60 to 540 MB each). MSBUILDDISABLENODEREUSE=1 makes them exit
    /// with the build; the compiler server is left alone (it idles out itself and speeds every build). Set unless the
    /// person's own environment already says.</summary>
    public static void NoBuildNodeReuse(ProcessStartInfo psi)
    {
        if (psi.Environment.TryGetValue("MSBUILDDISABLENODEREUSE", out var v) && !string.IsNullOrEmpty(v)) return;
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
    }

    public string? ScratchFolder(string name)
    {
        try { return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), name)).FullName; }
        catch (Exception) { return null; }
    }

    public string? FindClaude()
    {
        var env = Environment.GetEnvironmentVariable("CLAUDE_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (var n in names)
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, n))) return Path.Combine(dir, n);
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", names[0]);
        return File.Exists(local) ? local : null;
    }
}

/// <summary>The real launcher, for the composition root and the defaults of what takes one.</summary>
public static class AgentLaunchers
{
    public static readonly IAgentLauncher Real = new ProcessAgentLauncher();
}

sealed class ProcessAgentProcess(ProcessStartInfo psi) : IAgentProcess
{
    readonly Process _p = new() { StartInfo = psi, EnableRaisingEvents = true };

    public void Start()
    {
        try { _p.Start(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { throw new AgentStartException(e.Message); }
        _p.StandardInput.AutoFlush = true;
    }

    public TextReader Output => _p.StandardOutput;
    public TextReader Error => _p.StandardError;
    public void Write(string text) => _p.StandardInput.Write(text);
    public void WriteLine(string line) => _p.StandardInput.WriteLine(line);
    public void CloseInput() => _p.StandardInput.Close();
    public bool HasExited => _p.HasExited;
    public int ExitCode => _p.ExitCode;
    public void WaitForExit() => _p.WaitForExit();
    public Task WaitForExitAsync(CancellationToken cancel) => _p.WaitForExitAsync(cancel);
    public void Kill() { try { _p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } }
    public IDisposable? WatchLeftovers(Func<string, bool> leftBehind) => ChildProcesses.Leftovers(_p, leftBehind);
    public void Dispose() => _p.Dispose();
}
