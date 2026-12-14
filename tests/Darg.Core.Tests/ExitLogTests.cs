using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0258: exits.log says how each run of Darg began and ended, so a close is never again taken for a crash.</summary>
public class ExitLogTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("exitlog").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly DateTime At = new(2026, 12, 1, 5, 29, 12, 601);

    [Theory]
    [InlineData(true, "WindowClosing", true, "the × in Darg's title bar")]
    [InlineData(false, "WindowClosing", false, "a close from outside Darg's code: Alt+F4")]
    [InlineData(false, "Undefined", false, "a close from outside Darg's code")]
    [InlineData(false, "WindowClosing", true, "Darg's own code")]
    [InlineData(false, "ApplicationShutdown", true, "Darg shutting itself down")]
    [InlineData(false, "OSShutdown", false, "Windows signing out, restarting or shutting down")]
    [InlineData(false, "OwnerWindowClosing", false, "the window that owns it closing")]
    public void Each_close_says_what_asked_for_it(bool button, string reason, bool programmatic, string said)
    {
        var why = ExitLog.Why(button, reason, programmatic);
        Assert.StartsWith("closing: " + said, why);
        Assert.Contains(reason, why);
    }

    [Fact]
    public void Alt_and_the_window_in_front_go_with_it()
    {
        var why = ExitLog.Why(false, "WindowClosing", false, altDown: true, front: "Darg");
        Assert.EndsWith("; Alt was held; in front: Darg", why);
        Assert.DoesNotContain(";", ExitLog.Why(false, "WindowClosing", false));
    }

    [Fact]
    public void A_run_that_never_logged_its_end_is_named()
    {
        string[] lines =
        [
            ExitLog.Line(At, 11, "started from explorer.exe 1: x"),
            ExitLog.Line(At, 11, "closing: the × in Darg's title bar (WindowClosing, programmatic)"),
            ExitLog.Line(At, 11, "ended (exit code 0)"),
            ExitLog.Line(At, 22, "started from pwsh.exe 2: x"), // killed: nothing after
            ExitLog.Line(At, 33, "started from explorer.exe 1: x"),
            ExitLog.Line(At.AddSeconds(5), 33, "closing: a close from outside Darg's code (WindowClosing)"), // hung closing
            ExitLog.Line(At, 44, "started from explorer.exe 1: x"),
            ExitLog.Line(At, 44, "crashed: NullReferenceException: x (crash.log has the stack)"),
            ExitLog.Line(At, 55, "started from explorer.exe 1: x"), // still running
            "a line that isn't one of ours",
        ];
        var gone = ExitLog.Unfinished(lines, pid => pid == 55);
        Assert.Equal(2, gone.Count);
        Assert.Contains(gone, g => g.StartsWith("the run of pid 22 ") && g.Contains("ended without closing or exiting"));
        Assert.Contains(gone, g => g.StartsWith("the run of pid 33 ") && g.Contains("began closing at 2026-12-01 05:29:17.601 but never finished"));
    }

    [Fact]
    public void Begin_names_the_run_before_and_logs_this_one()
    {
        File.WriteAllLines(ExitLog.PathIn(_dir), [ExitLog.Line(At, 999_999_901, "started from explorer.exe 1: x")]);
        ExitLog.Begin(_dir, @"D:\Apps\Darg\Darg.Desktop.exe", new Darg.Core.Platform.Adapters.SystemEnvironment()); // the real process: its parent is looked up
        var lines = File.ReadAllLines(ExitLog.PathIn(_dir));
        Assert.Equal(3, lines.Length);
        Assert.Contains($"pid {Environment.ProcessId} · before this: the run of pid 999999901 ", lines[1]);
        Assert.Contains($"pid {Environment.ProcessId} · started from ", lines[2]);
        Assert.EndsWith(@": D:\Apps\Darg\Darg.Desktop.exe", lines[2]);
        Assert.DoesNotContain("unknown process", lines[2]);
    }

    [Fact]
    public void A_long_log_is_cut_to_its_newer_half()
    {
        var old = Enumerable.Range(0, 12_000).Select(i => ExitLog.Line(At, 7, $"ended (exit code {i})")).ToArray();
        File.WriteAllLines(ExitLog.PathIn(_dir), old);
        Assert.True(new FileInfo(ExitLog.PathIn(_dir)).Length > ExitLog.KeepBytes);
        ExitLog.Begin(_dir, "x", new FakeEnvironment());
        var lines = File.ReadAllLines(ExitLog.PathIn(_dir));
        Assert.Equal(6_001, lines.Length);
        Assert.EndsWith("(exit code 6000)", lines[0]);
    }
}
