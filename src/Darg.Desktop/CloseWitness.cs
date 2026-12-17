using System;
using Darg.Core;
using System.Runtime.InteropServices;

namespace Darg.Desktop;

static class CloseWitness
{
    public static bool AltDown()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return (GetAsyncKeyState(0x12) & 0x8000) != 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    public static string? Front(IProcessStarter processes, IEnvironment env)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var w = GetForegroundWindow();
            if (w == IntPtr.Zero) return "no window";
            if (GetWindowThreadProcessId(w, out var pid) == 0) return null;
            if (pid == env.ProcessId) return "Darg";
            return processes.NameOf((int)pid) is { } name ? $"{name} {pid}" : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or InvalidOperationException) { return null; }
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
