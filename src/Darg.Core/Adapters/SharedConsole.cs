using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Darg.Core.Platform;

/// <summary>One hidden console for every claude Darg starts (WOR-0327). Started with CreateNoWindow, each claude got a
/// windowless console of its own, so a conhost.exe each (about 8.5 MB working set, 1.9 MB private: 35 MB at 18 agents).
/// Darg is a GUI program with no console, so <see cref="Make"/> gives it one: a windowless cmd is started (its console
/// made as CreateNoWindow makes one: no window, and never handed to Windows Terminal, which only takes windowed
/// consoles), Darg attaches to that console and the cmd is let go; the console lives while anything is attached. From
/// then on <see cref="Use"/> starts claude without CreateNoWindow, so it inherits Darg's console and starts no conhost.
///
/// Only when Darg made it: a process that already has a console (a console build, the test host, run from a terminal)
/// keeps CreateNoWindow, so a child never shares a console someone can see or press Ctrl+C in; and until the console is
/// made (or if making it failed) claude is started as before, since a console child of a process with none would get a
/// new console with a window. Ctrl events reaching the console are ignored by Darg, as a program with no console never
/// gets them. What Claude Code starts with windowsHide (hook shells, git, PowerShell commands) still gets a console of its
/// own; that's its call, not Darg's. Windows only.</summary>
public static class SharedConsole
{
    static volatile bool _attached;
    static int _tried;
    static readonly HandlerRoutine Handler = _ => true; // held, so the delegate Windows calls is never collected

    /// <summary>Darg is attached to the console it made, so claude can be started on it.</summary>
    public static bool Attached => _attached;

    /// <summary>Why the console wasn't made, for the log; null when it was, or not tried yet.</summary>
    public static string? Why { get; private set; }

    /// <summary>Make the console and attach to it, once (later calls say how the first went). Blocks for as long as a cmd
    /// takes to start, so run it off the UI thread. Never throws.</summary>
    public static bool Make()
    {
        if (!OperatingSystem.IsWindows()) { Why = "not Windows"; return false; }
        if (Interlocked.Exchange(ref _tried, 1) == 1) return _attached;
        try
        {
            if (HasConsole()) { Why = "this process already has a console"; return false; }
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            };
            foreach (var a in new[] { "/d", "/q", "/k" }) psi.ArgumentList.Add(a); // waits on its stdin until that closes
            using var holder = Process.Start(psi)!;
            try
            {
                // its console is made as it initialises, after CreateProcess has returned: try until it's there
                var clock = Stopwatch.StartNew();
                while (!AttachConsole(holder.Id))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == ErrorAccessDenied) { Why = "this process already has a console"; return false; }
                    if (holder.HasExited || clock.Elapsed > TimeSpan.FromSeconds(5)) { Why = $"couldn't attach (error {err})"; return false; }
                    Thread.Sleep(10);
                }
                SetConsoleCtrlHandler(Handler, true);
                _attached = true;
                return true;
            }
            finally
            {
                try { holder.StandardInput.Close(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
                try { if (!holder.WaitForExit(2000)) holder.Kill(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
            }
        }
        catch (Exception e) { Why = e.Message; return false; }
    }

    /// <summary>Start this process on the shared console when Darg has one: CreateNoWindow off, so no conhost of its own.
    /// Leaves the start as it is otherwise.</summary>
    public static void Use(ProcessStartInfo psi)
    {
        if (_attached) psi.CreateNoWindow = false;
    }

    /// <summary>The processes attached to this process's console: none means it has none.</summary>
    public static int ConsoleProcesses()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var ids = new uint[64];
        return (int)GetConsoleProcessList(ids, (uint)ids.Length);
    }

    static bool HasConsole() => ConsoleProcesses() > 0;

    const int ErrorAccessDenied = 5;

    delegate bool HandlerRoutine(uint ctrlType);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleCtrlHandler(HandlerRoutine handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetConsoleProcessList(uint[] processList, uint count);
}
