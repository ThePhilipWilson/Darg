using System.Diagnostics;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>tools/test.ps1 giving up on a wait fails the run (WOR-0317): a run that tested nothing must never read as
/// passing to an agent or script looking only at the exit code. Runs a copy of the script in a throwaway folder, with
/// LOCALAPPDATA pointed there too so the machine's real test slots are never touched, and -WaitMinutes 0 so it gives
/// up within a couple of seconds, before anything is built.</summary>
public sealed class TestScriptGivesUpTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "darg-testps1-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    string Script()
    {
        var tools = Directory.CreateDirectory(Path.Combine(_dir, "repo", "tools")).FullName;
        var script = Path.Combine(tools, "test.ps1");
        File.Copy(Path.Combine(RepoRoot(), "tools", "test.ps1"), script, overwrite: true);
        return script;
    }

    [Fact]
    public void Giving_up_on_the_machines_test_slots_exits_non_zero()
    {
        if (!OperatingSystem.IsWindows()) return;
        var script = Script();
        var slots = Directory.CreateDirectory(Path.Combine(_dir, "localappdata", "Darg", "test-slots")).FullName;
        using var held = new FileStream(Path.Combine(slots, "slot1.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var who = "another run, pid 1"u8.ToArray();
        held.Write(who); held.Flush();

        var (code, output) = Run(script, "-Unit", "-WaitMinutes", "0");

        Assert.Contains("Giving up", output);
        Assert.Contains("No test slot", output);
        Assert.True(code != 0, $"exit code {code}: {output}");
    }

    [Fact]
    public void Giving_up_on_another_run_in_the_same_folder_exits_non_zero()
    {
        if (!OperatingSystem.IsWindows()) return;
        var script = Script();
        var shots = Directory.CreateDirectory(Path.Combine(_dir, "repo", ".shots")).FullName;
        using var held = new FileStream(Path.Combine(shots, "test.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);

        var (code, output) = Run(script, "-Unit", "-WaitMinutes", "0");

        Assert.Contains("Giving up", output);
        Assert.Contains("Another test run", output);
        Assert.True(code != 0, $"exit code {code}: {output}");
    }

    // WOR-0443: a memory reading WMI refuses must never end the run
    [Theory]
    [InlineData("1")]   // throws once, then reads
    [InlineData("9")]   // never reads: taken as not over the threshold after a few tries
    public void A_failed_memory_reading_does_not_end_the_run(string fails)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (code, output) = Run(Script(), new Dictionary<string, string> { ["DARG_TEST_WMI_FAILS"] = fails, ["DARG_TEST_COMMIT_PCT"] = "1000", ["DARG_TEST_STOP_AFTER_MEMORY"] = "1" }, "-Filter", "x", "-WaitMinutes", "0");

        Assert.Contains("Memory wait done.", output);
        Assert.Equal(0, code);
    }

    [Fact]
    public void Memory_over_the_threshold_still_holds_the_run()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (code, output) = Run(Script(), new Dictionary<string, string> { ["DARG_TEST_COMMIT_PCT"] = "1", ["DARG_TEST_STOP_AFTER_MEMORY"] = "1" }, "-Filter", "x", "-WaitMinutes", "0");

        Assert.Contains("committed (over 1%)", output);
        Assert.DoesNotContain("Memory wait done.", output);
        Assert.NotEqual(0, code);
    }

    // WOR-0388: a saturated drive holds a run (filtered ones too) and it starts once the drive drops
    Dictionary<string, string> DiskEnv(string reading)
    {
        var file = Path.Combine(_dir, "disk-reading.txt");
        File.WriteAllText(file, reading);
        return new() { ["DARG_TEST_DISK_READING"] = file, ["DARG_TEST_COMMIT_PCT"] = "1000", ["DARG_TEST_STOP_AFTER_DISK"] = "1" };
    }

    [Fact]
    public void A_saturated_drive_holds_a_filtered_run_until_it_drops()
    {
        if (!OperatingSystem.IsWindows()) return;
        var env = DiskEnv("99 12");
        var script = Script();
        var psi = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _dir,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Filter", "x", "-WaitMinutes", "5" }) psi.ArgumentList.Add(a);
        psi.Environment["LOCALAPPDATA"] = Path.Combine(_dir, "localappdata");
        psi.Environment["DARG_TEST_SLOTS"] = "1";
        foreach (var (k, v) in env) psi.Environment[k] = v;
        var text = new System.Text.StringBuilder();
        var waiting = new ManualResetEventSlim();
        void Line(string? l)
        {
            if (l is null) return;
            lock (text) text.AppendLine(l);
            // lower the reading only once the script has been seen holding on the saturated one, however slow it started
            if (l.Contains("waiting for it to drop")) { File.WriteAllText(env["DARG_TEST_DISK_READING"], "20 0"); waiting.Set(); }
        }
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
        var seen = waiting.Wait(TimeSpan.FromSeconds(120));
        var exited = p.WaitForExit(TimeSpan.FromSeconds(120));
        if (!exited) { try { p.Kill(entireProcessTree: true); } catch (Exception) { } }
        p.WaitForExit();
        string output; lock (text) output = text.ToString();
        var code = exited ? p.ExitCode : -1;
        Assert.True(seen, "the script never said it was waiting: " + output);

        Assert.Contains("99% busy, queue 12.0", output);
        Assert.Contains("waiting for it to drop", output);
        Assert.Contains("is down to 20% busy", output);
        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
    }

    [Theory]
    [InlineData("20 0")]    // not busy
    [InlineData("99 2")]    // busy but a short queue: one suite alone does this
    [InlineData("99 2 0.4")]   // and a loaded drive writes 20 small files in under a second
    public void A_drive_that_is_not_saturated_does_not_hold_the_run(string reading)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (code, output) = Run(Script(), DiskEnv(reading), "-Filter", "x", "-WaitMinutes", "0");

        Assert.DoesNotContain("waiting for it to drop", output);
        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
    }

    [Fact]
    public void A_drive_saturated_past_the_wait_limit_goes_ahead_saying_so()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (code, output) = Run(Script(), DiskEnv("99 12"), "-Filter", "x", "-WaitMinutes", "0");

        Assert.Contains("going ahead anyway", output);
        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
    }

    // WOR-0472: 2026-12-13 two suites froze every test host 36 to 77 s on a git commit with D: 100% busy at a queue of 1 to 2;
    // a queue that short never held a run, the time 20 small files took to write does
    [Fact]
    public void A_drive_too_slow_to_write_small_files_holds_the_run_whatever_its_queue()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (code, output) = Run(Script(), DiskEnv("100 1 6"), "-Filter", "x", "-WaitMinutes", "0");

        Assert.Contains("100% busy, queue 1.0, 6.0 s to write 20 small files", output);
        Assert.Contains("going ahead anyway", output);
        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
    }

    [Fact]
    public void The_disk_wait_can_be_turned_off()
    {
        if (!OperatingSystem.IsWindows()) return;
        var env = DiskEnv("99 12"); env["DARG_TEST_DISK_PCT"] = "0";
        var (code, output) = Run(Script(), env, "-Filter", "x", "-WaitMinutes", "0");

        Assert.DoesNotContain("waiting for it to drop", output);
        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
    }

    // WOR-0474: runs start one at a time, and a start held up by another run's admission never ends the run
    [Fact]
    public void Another_run_holding_the_start_lock_past_the_wait_limit_does_not_end_the_run()
    {
        if (!OperatingSystem.IsWindows()) return;
        var script = Script();
        var slots = Directory.CreateDirectory(Path.Combine(_dir, "localappdata", "Darg", "test-slots")).FullName;
        using var held = new FileStream(Path.Combine(slots, "admit.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var (code, output) = Run(script, new Dictionary<string, string> { ["DARG_TEST_DISK_READING"] = Path.Combine(_dir, "none"), ["DARG_TEST_COMMIT_PCT"] = "1000", ["DARG_TEST_STOP_AFTER_DISK"] = "1" }, "-Filter", "x", "-WaitMinutes", "0");

        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
    }

    [Fact]
    public async Task A_run_waits_for_the_start_lock_another_run_holds_and_goes_on_once_it_is_let_go()
    {
        if (!OperatingSystem.IsWindows()) return;
        var script = Script();
        var slots = Directory.CreateDirectory(Path.Combine(_dir, "localappdata", "Darg", "test-slots")).FullName;
        var held = new FileStream(Path.Combine(slots, "admit.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(3000); held.Dispose(); });
        var started = DateTime.UtcNow;

        var (code, output) = Run(script, new Dictionary<string, string> { ["DARG_TEST_DISK_READING"] = Path.Combine(_dir, "none"), ["DARG_TEST_COMMIT_PCT"] = "1000", ["DARG_TEST_STOP_AFTER_DISK"] = "1" }, "-Filter", "x", "-WaitMinutes", "2");
        await release;

        Assert.Contains("Disk wait done.", output);
        Assert.Equal(0, code);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromSeconds(3), "the run didn't wait for the start lock");
    }

    (int code, string output) Run(string script, params string[] args) => Run(script, new Dictionary<string, string>(), args);

    (int code, string output) Run(string script, Dictionary<string, string> env, params string[] args)
    {
        var psi = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _dir,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-File", script }.Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["LOCALAPPDATA"] = Path.Combine(_dir, "localappdata");
        psi.Environment["DARG_TEST_SLOTS"] = "1";
        foreach (var (k, v) in env) psi.Environment[k] = v;
        var (out_, err, code) = BoundedGit.Run(psi, "the test script, which should have given up", TimeSpan.FromSeconds(60));
        return (code, out_ + err);
    }

    static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Darg.sln"))) return d.FullName;
        throw new InvalidOperationException("Couldn't find Darg.sln above " + AppContext.BaseDirectory);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception) { }
    }
}
