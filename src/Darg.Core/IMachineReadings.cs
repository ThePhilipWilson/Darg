namespace Darg.Core.Platform;

/// <summary>What Darg reads of the machine's own state (WOR-0498): free disk space, the memory commit charge and the
/// load line for stalls.log. Replaces the static hooks <c>DiskSpace.Reader</c>, <c>MemoryCharge.Reader</c> and
/// <c>MachineLoad.Reader</c>: a feature takes one, and a test gives it a fake reading instead of the real disk.</summary>
public interface IMachineReadings
{
    /// <summary>Free bytes on the drive holding a path, or null when unknown.</summary>
    long? FreeBytes(string path);

    /// <summary>The percent of what the machine can commit that is committed, or null when it can't be read.</summary>
    double? CommitPercent();

    /// <summary>How loaded the machine is, as <see cref="MachineLoad.Read"/> words it; null when nothing could be read.</summary>
    string? Load();
}
