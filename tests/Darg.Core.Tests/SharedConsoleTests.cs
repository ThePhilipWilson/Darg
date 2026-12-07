using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0327: Darg's claude processes share one hidden console instead of a conhost each.</summary>
public class SharedConsoleTests
{
    [Fact]
    public void A_process_with_a_console_of_its_own_keeps_CreateNoWindow()
    {
        if (!OperatingSystem.IsWindows() || SharedConsole.ConsoleProcesses() == 0) return; // the test host has a console here
        Assert.False(SharedConsole.Make());
        Assert.False(SharedConsole.Attached);
        var psi = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true };
        SharedConsole.Use(psi);
        Assert.True(psi.CreateNoWindow);
    }

    /// <summary>The real thing in a process with no console, as Darg is: this test assembly's own Main
    /// (<see cref="Program"/>), run by dotnet started detached, makes the console, starts three children through
    /// <see cref="SharedConsole.Use"/> and counts the conhosts they made. Before WOR-0327 each made one.</summary>
    [Fact]
    public void Children_share_the_one_console_a_console_less_process_makes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "darg-sharedconsole-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var result = Path.Combine(dir, "result.json");
            var dll = typeof(Program).Assembly.Location;
            // WOR-0395: on a machine at its commit limit Windows can fail to start dotnet, or one of its children
            // (StartFailure), which says nothing about the console: run it again after each pause, as GitRunner does
            var code = 0;
            foreach (var pause in StartFailure.Pauses.Prepend(TimeSpan.Zero))
            {
                Thread.Sleep(pause);
                File.Delete(result);
                code = RunDetached(Dotnet(), $"exec \"{dll}\" shared-console \"{result}\"", TimeSpan.FromSeconds(120));
                var startFailed = File.Exists(result) ? File.ReadAllText(result).Contains("\"startFailed\":true") : StartFailure.Is(code, "", "");
                if (!startFailed) break;
            }
            Assert.True(File.Exists(result), $"the check wrote no result (dotnet exited {SyncRound.ExitText(code)})");
            using var json = JsonDocument.Parse(File.ReadAllText(result));
            var r = json.RootElement;
            if (r.TryGetProperty("error", out var err)) Assert.Fail(err.GetString());
            Assert.Equal(0, r.GetProperty("before").GetInt32()); // detached: no console of its own
            Assert.True(r.GetProperty("made").GetBoolean(), r.GetProperty("why").ToString());
            Assert.Equal(0, r.GetProperty("conhosts").GetInt32()); // none of the three made a console
            Assert.False(r.GetProperty("createNoWindow").GetBoolean());
            Assert.True(r.GetProperty("on").GetInt32() >= 4, $"on the console: {r.GetProperty("on")}"); // it and the three
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    /// <summary>The dotnet running the tests (dotnet test sets DOTNET_HOST_PATH), else dotnet on PATH.</summary>
    static string Dotnet()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0 && File.Exists(Path.Combine(dir, "dotnet.exe"))) return Path.Combine(dir, "dotnet.exe");
        return "dotnet.exe";
    }

    /// <summary>Start a process with no console at all (DETACHED_PROCESS), as a GUI program is, and wait for it.</summary>
    /// Its exit code, or 259 (STILL_ACTIVE) when it ran past <paramref name="wait"/>.
    static int RunDetached(string exe, string args, TimeSpan wait)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var cmd = new System.Text.StringBuilder($"\"{exe}\" {args}");
        if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, DETACHED_PROCESS, IntPtr.Zero, null, ref si, out var pi))
            throw new System.ComponentModel.Win32Exception();
        try
        {
            WaitForSingleObject(pi.hProcess, (uint)wait.TotalMilliseconds);
            return GetExitCodeProcess(pi.hProcess, out var code) ? unchecked((int)code) : 0;
        }
        finally { CloseHandle(pi.hProcess); CloseHandle(pi.hThread); }
    }

    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(IntPtr handle, out uint code);

    const uint DETACHED_PROCESS = 0x8;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string? applicationName, System.Text.StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
