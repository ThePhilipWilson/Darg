using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Platform;

/// <summary>One process's I/O counters at a moment: bytes read and written by its I/O calls (to disk, and to
/// network and devices too, as Windows counts them) and the page faults it had to read in from disk.</summary>
public sealed record ProcIo(int Pid, string Name, long Created, ulong ReadBytes, ulong WriteBytes, uint HardFaults);

/// <summary>Which processes are doing the most I/O (WOR-0363), for the line under a stall's machine reading when a
/// disk is over <see cref="MachineLoad.BusyAbove"/> busy: so what saturated D: just after agents started is named in
/// stalls.log rather than guessed. Read from every process at once with NtQuerySystemInformation's process list, as
/// Task Manager does, so no process has to be opened (a service or an elevated one would refuse). Windows, 64-bit only.</summary>
public static class ProcessIo
{
    /// <summary>Between the two readings the rates are taken over.</summary>
    public static TimeSpan Span { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How many processes the line names.</summary>
    public const int Top = 3;

    /// <summary>The line for stalls.log, read over <see cref="Span"/>; null when the counters can't be read here.</summary>
    public static string? Busiest()
    {
        if (Snapshot() is not { } before) return null;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        Thread.Sleep(Span);
        if (Snapshot() is not { } after) return null;
        return Line(before, after, System.Diagnostics.Stopwatch.GetElapsedTime(started));
    }

    /// <summary>"disk I/O over 0.3 s: MsMpEng (4120) read 210 MB/s, write 0.1 MB/s, 900 hard faults/s; Darg.Desktop (1234) read 3.0 MB/s, write 12 KB/s; …",
    /// the <see cref="Top"/> processes by bytes read and written a second between the two readings (a process is
    /// matched by its id and start time, so one that ended and had its id reused isn't), then the process with the
    /// most hard faults a second when it isn't among them and had at least <see cref="HardFaultsWorthNaming"/>.</summary>
    public static string Line(IReadOnlyList<ProcIo> before, IReadOnlyList<ProcIo> after, TimeSpan span)
    {
        var secs = Math.Max(span.TotalSeconds, 0.001);
        var was = new Dictionary<(int, long), ProcIo>();
        foreach (var p in before) was[(p.Pid, p.Created)] = p;
        var rates = new List<(ProcIo P, double Read, double Write, double Faults)>();
        foreach (var p in after)
        {
            if (!was.TryGetValue((p.Pid, p.Created), out var b)) continue;
            var read = p.ReadBytes >= b.ReadBytes ? (p.ReadBytes - b.ReadBytes) / secs : 0;
            var write = p.WriteBytes >= b.WriteBytes ? (p.WriteBytes - b.WriteBytes) / secs : 0;
            var faults = p.HardFaults >= b.HardFaults ? (p.HardFaults - b.HardFaults) / secs : 0;
            if (read > 0 || write > 0 || faults > 0) rates.Add((p, read, write, faults));
        }
        var sb = new StringBuilder($"disk I/O over {secs:0.0} s: ");
        var top = rates.Where(r => r.Read + r.Write > 0).OrderByDescending(r => r.Read + r.Write).Take(Top).ToList();
        if (top.Count == 0) sb.Append("no process read or wrote anything");
        sb.Append(string.Join("; ", top.Select(r =>
            $"{Name(r.P)} read {Rate(r.Read)}, write {Rate(r.Write)}" + (r.Faults >= 1 ? $", {r.Faults:0} hard faults/s" : ""))));
        if (rates.OrderByDescending(r => r.Faults).FirstOrDefault() is { P: not null } most
            && most.Faults >= HardFaultsWorthNaming && !top.Any(t => t.P == most.P))
            sb.Append(CultureInfo.InvariantCulture, $"; most hard faults: {Name(most.P)} {most.Faults:0}/s");
        return sb.ToString();
    }

    /// <summary>Hard faults a second below which the process with the most isn't named on its own.</summary>
    public const double HardFaultsWorthNaming = 50;

    static string Name(ProcIo p) => $"{(p.Name.Length > 0 ? p.Name : "?")} ({p.Pid})";

    /// <summary>"210 MB/s", "3.0 MB/s", "12 KB/s", "0 KB/s".</summary>
    public static string Rate(double bytesPerSecond)
    {
        var mb = bytesPerSecond / (1 << 20);
        if (mb >= 10) return $"{mb:0} MB/s";
        if (mb >= 1) return $"{mb:0.0} MB/s";
        return $"{bytesPerSecond / 1024:0} KB/s";
    }

    // SYSTEM_PROCESS_INFORMATION on 64-bit Windows: the offsets of the fields read (winternl.h, and as Process
    // Hacker's ntexapi.h names them; stable since Windows 7)
    const int OffNext = 0, OffHardFaults = 16, OffCreate = 32, OffNameLength = 56, OffNameBuffer = 64, OffPid = 80,
        OffReadBytes = 232, OffWriteBytes = 240;
    const int SystemProcessInformation = 5;
    const uint StatusInfoLengthMismatch = 0xC0000004;
    static int _size = 1 << 20;

    /// <summary>Every process's counters now; null off Windows, on 32-bit, or when the call fails.</summary>
    public static IReadOnlyList<ProcIo>? Snapshot()
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8) return null;
        for (var tries = 0; tries < 5; tries++)
        {
            var size = Volatile.Read(ref _size);
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    Volatile.Write(ref _size, Math.Max(size * 2, needed + (1 << 16)));
                    continue;
                }
                if (status != 0) return null;
                var list = new List<ProcIo>(512);
                var at = buffer;
                while (true)
                {
                    var pid = (int)Marshal.ReadInt64(at, OffPid);
                    if (pid != 0)
                    {
                        var length = (ushort)Marshal.ReadInt16(at, OffNameLength);
                        var name = Marshal.ReadIntPtr(at, OffNameBuffer) is var p && p != IntPtr.Zero && length > 0 ? Marshal.PtrToStringUni(p, length / 2) : "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                        list.Add(new ProcIo(pid, name, Marshal.ReadInt64(at, OffCreate),
                            (ulong)Marshal.ReadInt64(at, OffReadBytes), (ulong)Marshal.ReadInt64(at, OffWriteBytes),
                            (uint)Marshal.ReadInt32(at, OffHardFaults)));
                    }
                    var next = Marshal.ReadInt32(at, OffNext);
                    if (next == 0) break;
                    at += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    [DllImport("ntdll.dll")]
    static extern uint NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
}
