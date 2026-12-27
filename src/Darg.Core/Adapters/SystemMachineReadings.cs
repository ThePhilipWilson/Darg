namespace Darg.Core.Platform.Adapters;

public sealed class SystemMachineReadings : IMachineReadings
{
    public long? FreeBytes(string path) => DiskSpace.FreeOn(path);
    public double? CommitPercent() => MemoryCharge.Read();
    public string? Load() => MachineLoad.Read();

    public Reading ProcessReading(TimeProvider clock)
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        return new Reading(clock.GetLocalNow().DateTime, p.TotalProcessorTime, p.WorkingSet64, GC.GetGCMemoryInfo().HeapSizeBytes,
            GC.CollectionCount(2), GC.GetTotalPauseDuration(), ThreadPool.ThreadCount, ThreadPool.PendingWorkItemCount);
    }
}
