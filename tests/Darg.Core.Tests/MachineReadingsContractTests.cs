#pragma warning disable RS0030, SEAM001 // contract test of IMachineReadings, run against the real Windows counters and the fake
using Microsoft.Extensions.Time.Testing;
using Darg.Core.Platform.Adapters;

namespace Darg.Core.Tests;

public abstract class MachineReadingsContract
{
    protected abstract IMachineReadings Make();

    [Fact]
    public void Free_space_is_unknown_or_not_negative() =>
        Assert.True(Make().FreeBytes(Path.GetTempPath()) is null or >= 0);

    [Fact]
    public void The_commit_charge_is_unknown_or_a_percent() =>
        Assert.True(Make().CommitPercent() is null or (>= 0 and <= 100));

    [Fact]
    public void The_process_reading_has_memory_threads_and_the_clocks_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        var r = Make().ProcessReading(clock);
        Assert.Equal(clock.GetLocalNow().DateTime, r.At);
        Assert.True(r.WorkingSet > 0 && r.GcHeap >= 0 && r.Threads > 0 && r.Cpu >= TimeSpan.Zero);
    }

    [Fact]
    public void The_load_line_is_unknown_or_has_words() =>
        Assert.True(Make().Load() is null or { Length: > 0 });
}

public sealed class SystemMachineReadingsContractTests : MachineReadingsContract
{
    protected override IMachineReadings Make() => new SystemMachineReadings();

    [Fact]
    public void The_drive_the_temp_folder_is_on_has_space_to_read() =>
        Assert.NotNull(new SystemMachineReadings().FreeBytes(Path.GetTempPath()));
}

public sealed class FakeMachineReadingsContractTests : MachineReadingsContract
{
    protected override IMachineReadings Make() => new FakeMachineReadings { LoadText = "commit 10%" };

    [Fact]
    public void A_test_sets_what_each_reading_says()
    {
        var fake = new FakeMachineReadings { Free = p => p.Contains("data") ? 3 : 9, Commit = 77, LoadText = null };
        Assert.Equal(3, fake.FreeBytes("data"));
        Assert.Equal(9, fake.FreeBytes("repo"));
        Assert.Equal(77, fake.CommitPercent());
        Assert.Null(fake.Load());
    }
}
