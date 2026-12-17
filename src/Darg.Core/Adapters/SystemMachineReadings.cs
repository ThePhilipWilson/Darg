namespace Darg.Core.Platform.Adapters;

public sealed class SystemMachineReadings : IMachineReadings
{
    public long? FreeBytes(string path) => DiskSpace.FreeOn(path);
    public double? CommitPercent() => MemoryCharge.Read();
    public string? Load() => MachineLoad.Read();
}
