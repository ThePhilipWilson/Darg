using System.Runtime.InteropServices;

namespace Darg.Core.Agents;

public static class MemoryCharge
{
    public const int DefaultPercent = 85;

    static int? _hold;

    public static int HoldAbovePercent
    {
        get => _hold ?? DefaultPercent;
        set => _hold = value;
    }

    public static void Load(AppSettings settings) => _hold = Math.Clamp(settings.MemoryHoldPercent, 0, 100);

    public static string? Set(int percent, string instanceFolder, IFileStore files)
    {
        percent = Math.Clamp(percent, 0, 100);
        HoldAbovePercent = percent;
        var settings = AppSettings.Load(instanceFolder, files);
        if (settings.MemoryHoldPercent == percent) return null;
        settings.MemoryHoldPercent = percent;
        return settings.Save(instanceFolder, files);
    }

    public static bool Holds(double? percent) => HoldAbovePercent > 0 && percent is { } p && p > HoldAbovePercent;

    public static string Why(double percent) =>
        $"Waiting for memory: {percent:0}% of what the machine can commit is committed (new agents wait above {HoldAbovePercent}%, Settings). Starts by itself once it drops.";

    public static string Words(int percent) => percent <= 0
        ? "Off: new agents start whatever the machine's memory commitment."
        : $"A new agent waits to start (\"waiting for memory\") while over {percent}% of what the machine can commit is committed, and starts once it drops. " +
          "Agents already started, and messages to them, are never held.";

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

    public static double? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            return GetPerformanceInfo(out var i, Marshal.SizeOf<PerformanceInformation>()) && i.CommitLimit > 0
                ? 100.0 * i.CommitTotal / i.CommitLimit : null;
        }
        catch { return null; }
    }
}
