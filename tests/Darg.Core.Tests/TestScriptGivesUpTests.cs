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

    (int code, string output) Run(string script, params string[] args) => Run(script, new Dictionary<string, string>(), args);

    (int code, string output) Run(string script, Dictionary<string, string> env, params string[] args)
    {
        var psi = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _dir,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-File", script }.Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["LOCALAPPDATA"] = Path.Combine(_dir, "localappdata");
        psi.Environment["DARG_TEST_SLOTS"] = "1";
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var out_ = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), "the script didn't give up");
        return (p.ExitCode, out_ + err.Result);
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
