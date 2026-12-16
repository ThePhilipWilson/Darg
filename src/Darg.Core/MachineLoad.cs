using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Platform;

/// <summary>How loaded the machine is, as words for stalls.log (WOR-0301): the commit charge and free memory
/// (GetPerformanceInfo), pages read in from disk per second (hard faults: a trimmed or paged-out process waits on
/// those), and per physical disk its queue now and how busy it was (PDH counters, sampled twice
/// <see cref="Span"/> apart). Read from the stall watchdog's thread at a second into a stall, so a stall with no
/// stack still says whether memory or the drive was the bottleneck. Windows only; elsewhere null.</summary>
public static class MachineLoad
{
    /// <summary>Between the two PDH samples, which rates (busy, page reads) are taken over.</summary>
    public static TimeSpan Span { get; set; } = TimeSpan.FromMilliseconds(100);

    static readonly object Lock = new();
    static IntPtr _query, _queue, _idle, _pageReads;
    static bool _failed;

    /// <summary>A disk busier than this (percent) has the processes doing the most I/O named under the machine line (WOR-0363).</summary>
    public const double BusyAbove = 90;

    /// <summary>"commit 91%, 1.2 GB RAM free, 340 page reads/s, disk 0 C: queue 0 busy 3%, 1 D: queue 14 busy 100%"; null when nothing could be read.
    /// When a disk is over <see cref="BusyAbove"/> busy, a second line follows naming the processes doing the most
    /// I/O (<see cref="ProcessIo"/>, WOR-0363): "disk I/O over 0.3 s: MsMpEng (4120) read 210 MB/s, write 0.1 MB/s, 900 hard faults/s; …".</summary>
    public static string? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var parts = new List<string>();
        try
        {
            if (GetPerformanceInfo(out var i, Marshal.SizeOf<PerformanceInformation>()) && i.CommitLimit > 0)
            {
                parts.Add($"commit {100.0 * i.CommitTotal / i.CommitLimit:0}%");
                parts.Add($"{(double)i.PhysicalAvailable * i.PageSize / (1L << 30):0.0} GB RAM free");
            }
        }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"MachineLoad: {swallowed.Message}"); }
        double busiest = 0;
        try { if (Disks(out busiest) is { } d) parts.Add(d); }
        catch (Exception e) { parts.Add($"disk counters failed: {e.GetType().Name}"); }
        return parts.Count == 0 ? null : WithIo(string.Join(", ", parts), busiest, ProcessIo.Busiest);
    }

    /// <summary>The machine line, and under it the busiest processes' I/O (<paramref name="io"/>, read only then)
    /// when the busiest disk is over <see cref="BusyAbove"/>.</summary>
    public static string WithIo(string machine, double busiestDisk, Func<string?> io)
    {
        if (busiestDisk <= BusyAbove) return machine;
        string? line;
        try { line = io(); }
        catch (Exception e) { line = $"disk I/O couldn't be read: {e.GetType().Name}"; }
        return line is null ? machine : machine + "\n" + line;
    }

    static string? Disks(out double busiest)
    {
        busiest = 0;
        lock (Lock)
        {
            if (_failed) return null;
            if (_query == IntPtr.Zero && !Open()) { _failed = true; return null; }
            if (PdhCollectQueryData(_query) != 0) return null;
            Thread.Sleep(Span);
            if (PdhCollectQueryData(_query) != 0) return null;
            var queue = Values(_queue);
            var idle = Values(_idle);
            var sb = new StringBuilder();
            if (Values(_pageReads).FirstOrDefault() is { Name: not null } pr) sb.Append(CultureInfo.InvariantCulture, $"{pr.Value:0} page reads/s");
            var disks = queue.Where(q => q.Name != "_Total").ToList();
            foreach (var d in idle.Where(x => x.Name is not null and not "_Total")) busiest = Math.Max(busiest, Math.Clamp(100 - d.Value, 0, 100));
            if (disks.Count > 0)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append("disk ").Append(string.Join(", ", disks.Select(q =>
                {
                    var busy = idle.FirstOrDefault(x => x.Name == q.Name);
                    return busy.Name is null ? $"{q.Name} queue {q.Value:0}" : $"{q.Name} queue {q.Value:0} busy {Math.Clamp(100 - busy.Value, 0, 100):0}%";
                })));
            }
            return sb.Length == 0 ? null : sb.ToString();
        }
    }

    static bool Open()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return false; }
        var ok = PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\Current Disk Queue Length", IntPtr.Zero, out _queue) == 0;
        if (PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out _idle) != 0) _idle = IntPtr.Zero;
        if (PdhAddEnglishCounterW(_query, @"\Memory\Page Reads/sec", IntPtr.Zero, out _pageReads) != 0) _pageReads = IntPtr.Zero;
        return ok;
    }

    const uint PdhFmtDouble = 0x200, PdhFmtNoCap100 = 0x8000, PdhMoreData = 0x800007D2;

    static List<(string? Name, double Value)> Values(IntPtr counter)
    {
        var list = new List<(string?, double)>();
        if (counter == IntPtr.Zero) return list;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble | PdhFmtNoCap100, ref size, out _, IntPtr.Zero) != PdhMoreData || size == 0) return list;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble | PdhFmtNoCap100, ref size, out var count, buffer) != 0) return list;
            var itemSize = Marshal.SizeOf<CounterItem>();
            for (var n = 0; n < count; n++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + n * itemSize);
                if (item.Status is 0 or 1) list.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value)); // PDH_CSTATUS_VALID_DATA, NEW_DATA
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem { public IntPtr Name; public uint Status; public double Value; }

    [StructLayout(LayoutKind.Sequential)]
    struct PerformanceInformation
    {
        public int Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public int HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool GetPerformanceInfo(out PerformanceInformation info, int size);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);
}
