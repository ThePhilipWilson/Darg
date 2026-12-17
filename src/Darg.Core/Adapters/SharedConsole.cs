using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Darg.Core.Platform;

public static class SharedConsole
{
    static volatile bool _attached;
    static int _tried;
    static readonly HandlerRoutine Handler = _ => true;

    public static bool Attached => _attached;

    public static string? Why { get; private set; }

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
            foreach (var a in new[] { "/d", "/q", "/k" }) psi.ArgumentList.Add(a);
            using var holder = Process.Start(psi)!;
            try
            {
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

    public static void Use(ProcessStartInfo psi)
    {
        if (_attached) psi.CreateNoWindow = false;
    }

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
