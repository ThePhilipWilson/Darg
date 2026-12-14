namespace Darg.Core.Platform.Adapters;

/// <summary>The real <see cref="IMachineReadings"/>: the drive, Windows' commit charge and PDH counters (WOR-0498).</summary>
public sealed class SystemMachineReadings : IMachineReadings
{
    public long? FreeBytes(string path) => DiskSpace.FreeOn(path);
    public double? CommitPercent() => MemoryCharge.Read();
    public string? Load() => MachineLoad.Read();
}
