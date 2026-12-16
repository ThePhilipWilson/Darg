using System;
using Darg.Core;
using System.Runtime.InteropServices;

namespace Darg.Desktop;

/// <summary>What can be seen of the moment the window is asked to close (WOR-0258): whether Alt is held (Alt+F4) and
/// which program's window is in front. Windows doesn't say who sent a WM_CLOSE, so this is the next best thing.
/// Windows only; elsewhere both are unknown.</summary>
static class CloseWitness
{
    public static bool AltDown()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return (GetAsyncKeyState(0x12) & 0x8000) != 0; } // VK_MENU
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>The program whose window is in front, as "Darg" for this one, else its exe name and id; null if unknown.</summary>
    public static string? Front(IProcessStarter processes, IEnvironment env)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var w = GetForegroundWindow();
            if (w == IntPtr.Zero) return "no window";
            if (GetWindowThreadProcessId(w, out var pid) == 0) return null; // no thread: the window went as it was read
            if (pid == env.ProcessId) return "Darg";
            return processes.NameOf((int)pid) is { } name ? $"{name} {pid}" : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or InvalidOperationException) { return null; }
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
