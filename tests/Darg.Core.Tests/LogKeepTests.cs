using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0425: a log past its cap rolls into a dated file and the older lines stay readable for a week.</summary>
public sealed class LogKeepTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "logkeep-" + Guid.NewGuid().ToString("N"));
    string Log => Path.Combine(_dir, "stalls.log");
    public LogKeepTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static string Line(DateTime at) => $"{at:yyyy-MM-dd HH:mm:ss} stall 300 ms" + Environment.NewLine;

    [Fact]
    public void A_log_past_its_cap_rolls_into_a_dated_file_and_keeps_the_older_lines_in_order()
    {
        var start = new DateTime(2026, 12, 1, 8, 0, 0);
        var all = new List<string>();
        // 7 days, one line a minute-ish, a cap of 1 KB: many rolls
        for (var i = 0; i < 7 * 24 * 4; i++)
        {
            var l = Line(start.AddMinutes(i * 15));
            all.Add(l);
            LogKeep.Append(Log, l, now: start.AddMinutes(i * 15), cap: 1000);
        }
        Assert.True(LogKeep.Rolled(Log).Count > 10);
        var read = LogKeep.All(Log).SelectMany(File.ReadAllLines).ToList();
        Assert.Equal(all.Select(l => l.TrimEnd()), read); // every line, in time order, none lost
    }

    [Fact]
    public void Analyze_says_a_log_covers_nothing_rather_than_failing_when_it_has_no_lines()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "tools", "perf", "analyze.ps1"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        File.WriteAllText(Path.Combine(_dir, "stalls.log"), "2026-12-09 10:00:00 stall 400 ms: A 300 (x1) · 100 ms in no section" + Environment.NewLine);
        var psi = new System.Diagnostics.ProcessStartInfo("pwsh", ["-NoProfile", "-File", Path.Combine(dir!, "tools", "perf", "analyze.ps1"), "-InstanceHome", _dir, "-Since", "2027-01-01"])
        { RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var (o, e) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        Assert.True(p.WaitForExit(60_000));
        Assert.Equal(0, p.ExitCode);
        Assert.Contains("stalls covers nothing since 2027-01-01", o.Result);
        Assert.Contains("perf covers nothing since 2027-01-01", o.Result);
        Assert.DoesNotContain("InvalidOperation", e.Result);
    }

    [Fact]
    public void Files_older_than_the_keep_days_go_and_younger_ones_stay_whatever_their_size()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0);
        var old = Path.Combine(_dir, "stalls.20261201-000000.old.log");
        var young = Path.Combine(_dir, "stalls.20261205-000000.old.log");
        File.WriteAllText(old, "old\n"); File.SetLastWriteTime(old, now.AddDays(-9));
        File.WriteAllText(young, "young\n"); File.SetLastWriteTime(young, now.AddDays(-5));
        File.WriteAllText(Log, new string('x', 2000));
        LogKeep.Append(Log, "new\n", now, cap: 1000);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.Equal(3, LogKeep.All(Log).Count); // the young one, the one just rolled and the new current
    }

    [Fact]
    public void The_total_cap_drops_the_oldest_first_and_the_legacy_old_log_is_read_first()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0);
        File.WriteAllText(Path.Combine(_dir, "stalls.old.log"), "legacy\n");
        File.SetLastWriteTime(Path.Combine(_dir, "stalls.old.log"), now.AddDays(-1));
        Assert.Equal("stalls.old.log", Path.GetFileName(LogKeep.All(Log)[0]));
        for (var i = 0; i < 4; i++)
        {
            var f = Path.Combine(_dir, $"stalls.2026120{i + 1}-000000.old.log");
            File.WriteAllText(f, new string('x', 600)); File.SetLastWriteTime(f, now.AddDays(-1));
        }
        File.WriteAllText(Log, new string('x', 2000));
        LogKeep.Append(Log, "new\n", now, cap: 1000, totalCap: 2000); // rolled total after the roll is 3300+: oldest go
        var names = LogKeep.Rolled(Log).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("stalls.old.log", names);
        Assert.DoesNotContain("stalls.20261201-000000.old.log", names);
        Assert.True(LogKeep.Rolled(Log).Sum(p => new FileInfo(p).Length) <= 2000);
    }
}
