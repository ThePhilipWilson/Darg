using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IMachineReadings"/> a test sets (WOR-0498): plenty of disk and a low commit charge unless it says
/// otherwise, so the machine's real state never holds an agent in a test. Read from pool threads while the test sets them:
/// each is a plain field read, so set one before the flow that reads it, or between its readings.</summary>
public sealed class FakeMachineReadings : IMachineReadings
{
    /// <summary>Free bytes by path; null for unknown.</summary>
    public Func<string, long?> Free { get; set; } = _ => 500 * DiskSpace.Gb;
    public double? Commit { get; set; } = 10;
    public string? LoadText { get; set; }

    public long? FreeBytes(string path) => Free(path);
    public double? CommitPercent() => Commit;
    public string? Load() => LoadText;
}
