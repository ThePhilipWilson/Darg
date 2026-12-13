using System.Runtime.InteropServices;

namespace Darg.Core.Agents;

/// <summary>The machine's commit charge (WOR-0294): the share of what Windows can commit that is committed. A live agent's
/// claude.exe is about 0.5 GB of commit whatever it does (WOR-0292), and running out of commit bluescreened the PC on
/// 2026-11-20 (WOR-0170). While the charge is over <see cref="HoldAbovePercent"/> (<c>memoryHoldPercent</c> in
/// <c>settings.json</c>, default 85, 0 off) a new agent waits as Pending with the reason "waiting for memory", like a reached cap
/// (<see cref="AgentCap"/>) and a nearly full drive (<see cref="DiskSpace"/>), and starts once the charge drops. A message to an
/// agent already started is never held. Only Windows is read; elsewhere there is no reading and nothing is held.</summary>
public static class MemoryCharge
{
    public const int DefaultPercent = 85;

    static int? _hold;

    /// <summary>The percent above which new agents wait; 0 means never.</summary>
    public static int HoldAbovePercent
    {
        get => _hold ??= Math.Clamp(AppSettings.Load().MemoryHoldPercent, 0, 100);
        set => _hold = value;
    }

    /// <summary>Take the setting from settings already read (the app at start, a synced change).</summary>
    public static void Load(AppSettings settings) => _hold = Math.Clamp(settings.MemoryHoldPercent, 0, 100);

    /// <summary>Set it and save it to settings.json; null when saved, else why not (it holds for this run all the same).</summary>
    public static string? Set(int percent, string? instanceFolder = null)
    {
        percent = Math.Clamp(percent, 0, 100);
        HoldAbovePercent = percent;
        var settings = AppSettings.Load(instanceFolder);
        if (settings.MemoryHoldPercent == percent) return null;
        settings.MemoryHoldPercent = percent;
        return settings.Save(instanceFolder);
    }

    /// <summary>The percent committed now, or null when it can't be read. Tests replace it with a fake reading.</summary>
    public static Func<double?> Reader { get; set; } = Read;

    /// <summary>Whether a charge is over the threshold.</summary>
    public static bool Holds(double? percent) => HoldAbovePercent > 0 && percent is { } p && p > HoldAbovePercent;

    /// <summary>Why a held agent waits, its activity line.</summary>
    public static string Why(double percent) =>
        $"Waiting for memory: {percent:0}% of what the machine can commit is committed (new agents wait above {HoldAbovePercent}%, Settings). Starts by itself once it drops.";

    /// <summary>Settings' words for the threshold.</summary>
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
