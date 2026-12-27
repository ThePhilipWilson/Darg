using Darg.Core;

namespace Darg.Core.Tests;

public sealed class FakeMachineReadings : IMachineReadings
{
    public Func<string, long?> Free { get; set; } = _ => 500 * DiskSpace.Gb;
    public double? Commit { get; set; } = 10;
    public string? LoadText { get; set; }
    public Reading Process { get; set; } = new(DateTime.UnixEpoch, TimeSpan.FromSeconds(1), 100 << 20, 50 << 20, 2, TimeSpan.Zero, 8, 0);

    public long? FreeBytes(string path) => Free(path);
    public double? CommitPercent() => Commit;
    public string? Load() => LoadText;
    public Reading ProcessReading(TimeProvider clock) => Process with { At = clock.GetLocalNow().DateTime };
}
