using Darg.Core;

namespace Darg.Core.Tests;

public sealed class FakeMachineReadings : IMachineReadings
{
    public Func<string, long?> Free { get; set; } = _ => 500 * DiskSpace.Gb;
    public double? Commit { get; set; } = 10;
    public string? LoadText { get; set; }

    public long? FreeBytes(string path) => Free(path);
    public double? CommitPercent() => Commit;
    public string? Load() => LoadText;
}
