using System.Diagnostics;

namespace Darg.Core.Platform.Adapters;

public sealed class SystemProcessProbe : IProcessProbe
{
    public static readonly SystemProcessProbe Instance = new();

    public int CurrentId => Environment.ProcessId;

    public ProcessLook Look(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return new(false, null);
            return new(true, StartOf(p));
        }
        catch (ArgumentException) { return new(false, null); }
        catch (InvalidOperationException) { return new(false, null); }
    }

    static long? StartOf(Process p)
    {
        try { return p.StartTime.ToUniversalTime().Ticks; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }
}
