using System;
using System.Diagnostics;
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
    public static string? Front()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var w = GetForegroundWindow();
            if (w == IntPtr.Zero) return "no window";
            GetWindowThreadProcessId(w, out var pid);
            if (pid == Environment.ProcessId) return "Darg";
            using var p = Process.GetProcessById((int)pid);
            return $"{p.ProcessName} {pid}";
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException or InvalidOperationException) { return null; }
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
