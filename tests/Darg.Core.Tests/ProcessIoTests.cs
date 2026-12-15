using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0363: on 2026-12-06 at 08:54 and 08:57 D: was 96 to 100% busy with 900 to 1350 page reads a second
/// just after Darg started agents, and nothing said which program did it. Now a stall whose machine reading finds a
/// disk over 90% busy names the three processes doing the most I/O, with their rates.</summary>
public sealed class ProcessIoTests : IDisposable
{
    static readonly long Tick = Stopwatch.Frequency / 1000;
    readonly string _dir = Directory.CreateTempSubdirectory("darg-procio").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    const ulong MB = 1 << 20;

    [Fact]
    public void The_line_names_the_top_three_by_bytes_with_their_rates_then_the_worst_faulter_left_out()
    {
        ProcIo[] before =
        [
            new(4120, "MsMpEng", 100, 0, 0, 0),
            new(1234, "Darg.Desktop", 200, 10 * MB, 0, 0),
            new(5678, "dotnet", 300, 0, 0, 0),
            new(42, "git", 400, 0, 0, 0),
            new(77, "claude", 500, 0, 0, 0),
            new(99, "SearchIndexer", 600, 0, 0, 0),
            new(8, "quiet", 700, 5 * MB, 5 * MB, 3),
        ];
        ProcIo[] after =
        [
            new(4120, "MsMpEng", 100, 105 * MB, 0, 450),   // 210 MB/s read, 900 hard faults/s over 0.5 s
            new(1234, "Darg.Desktop", 200, 11 * MB + MB / 2, 6 * 1024, 0),   // 3.0 MB/s read, 12 KB/s write
            new(5678, "dotnet", 300, 0, 4 * MB, 0),                          // 8.0 MB/s write
            new(42, "git", 400, MB, 0, 0),                                   // 2.0 MB/s: fourth, left out
            new(77, "claude", 500, 0, 0, 600),                               // no bytes, 1200 hard faults/s: more than MsMpEng
            new(99, "SearchIndexer", 9999, 900 * MB, 0, 0),                  // the id reused by a new process: not compared
            new(8, "quiet", 700, 5 * MB, 5 * MB, 3),                         // did nothing
        ];

        var line = ProcessIo.Line(before, after, TimeSpan.FromMilliseconds(500));

        Assert.Equal("disk I/O over 0.5 s: MsMpEng (4120) read 210 MB/s, write 0 KB/s, 900 hard faults/s; "
            + "dotnet (5678) read 0 KB/s, write 8.0 MB/s; Darg.Desktop (1234) read 3.0 MB/s, write 12 KB/s; "
            + "most hard faults: claude (77) 1200/s", line);
    }

    [Fact]
    public void A_line_with_nothing_moving_says_so_and_names_no_faulter_under_the_floor()
    {
        ProcIo[] before = [new(1, "a", 1, 0, 0, 0), new(2, "b", 1, 0, 0, 0)];
        ProcIo[] after = [new(1, "a", 1, 0, 0, 0), new(2, "b", 1, 0, 0, 10)]; // 20 hard faults/s: under the floor

        Assert.Equal("disk I/O over 0.5 s: no process read or wrote anything", ProcessIo.Line(before, after, TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public void Only_a_disk_over_90_percent_busy_reads_the_processes()
    {
        var reads = 0;
        string? Io() { reads++; return "disk I/O over 0.3 s: git (42) read 80 MB/s, write 0 KB/s"; }

        Assert.Equal("disk 1 D: busy 90%", MachineLoad.WithIo("disk 1 D: busy 90%", 90, Io));
        Assert.Equal(0, reads);
        Assert.Equal("disk 1 D: busy 96%\ndisk I/O over 0.3 s: git (42) read 80 MB/s, write 0 KB/s", MachineLoad.WithIo("disk 1 D: busy 96%", 96, Io));
        Assert.Equal("x", MachineLoad.WithIo("x", 100, () => null));
        Assert.Equal("x\ndisk I/O couldn't be read: InvalidOperationException", MachineLoad.WithIo("x", 100, () => throw new InvalidOperationException()));
    }

    [Fact]
    public void A_stall_with_a_saturated_disk_logs_the_disk_IO_line_under_its_machine_line()
    {
        long now = 0;
        var log = Path.Combine(_dir, "stalls.log");
        var watch = new StallWatch
        {
            Clock = new TickClock(() => Interlocked.Read(ref now)), LogFile = log, Sampler = () => "Wait\n",
            Machine = () => "commit 80%, disk 1 D: queue 14 busy 100%\ndisk I/O over 0.3 s: MsMpEng (4120) read 210 MB/s, write 0 KB/s",
        };
        watch.Beat();
        Interlocked.Exchange(ref now, 1100 * Tick);
        watch.Watch();
        Interlocked.Exchange(ref now, 2000 * Tick);
        watch.Beat();
        watch.Flush();

        var lines = File.ReadAllLines(log);
        var at = Array.FindIndex(lines, l => l.StartsWith("    machine at 1.1 s: "));
        Assert.True(at > 0, string.Join("\n", lines));
        Assert.Equal("    machine at 1.1 s: commit 80%, disk 1 D: queue 14 busy 100%", lines[at]);
        Assert.Equal("    disk I/O over 0.3 s: MsMpEng (4120) read 210 MB/s, write 0 KB/s", lines[at + 1]);
    }

    /// <summary>Checks the reading's offsets into Windows' process list against this process: its name, its start time,
    /// and the bytes it reads and writes.</summary>
    [Fact]
    public void The_snapshot_reads_this_processes_name_start_and_bytes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var self = Process.GetCurrentProcess();
        var before = ProcessIo.Snapshot();
        Assert.NotNull(before);
        var mine = Assert.Single(before, p => p.Pid == Environment.ProcessId);
        Assert.Equal(self.ProcessName, mine.Name, ignoreCase: true);
        Assert.InRange(mine.Created - self.StartTime.ToUniversalTime().ToFileTimeUtc(), -10_000_000L, 10_000_000L);
        Assert.True(before.Count > 10);

        var file = Path.Combine(_dir, "four.bin");
        File.WriteAllBytes(file, new byte[4 * MB]);
        _ = File.ReadAllBytes(file);

        var after = Assert.Single(ProcessIo.Snapshot()!, p => p.Pid == Environment.ProcessId);
        Assert.True(after.ReadBytes - mine.ReadBytes >= 4 * MB, $"read {after.ReadBytes - mine.ReadBytes}");
        Assert.True(after.WriteBytes - mine.WriteBytes >= 4 * MB, $"wrote {after.WriteBytes - mine.WriteBytes}");
    }
}
