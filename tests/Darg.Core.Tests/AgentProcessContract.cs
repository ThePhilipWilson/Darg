using Darg.Core.Agents;
using Darg.Core.Agents.Adapters;
using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0492: what <see cref="IAgentProcess"/> promises, run on the real adapter and on the fake. The program
/// both stand for echoes each line it is written as <c>echo:line</c>, and when its stdin closes says <c>bye</c> on stderr
/// and exits 3.</summary>
public abstract class AgentProcessContract
{
    protected abstract IAgentLauncher Launcher { get; }
    protected abstract AgentLaunch Echo();
    protected abstract AgentLaunch Missing();

    IAgentProcess Started()
    {
        var p = Launcher.Create(Echo());
        p.Start();
        return p;
    }

    [Fact]
    public void A_line_written_is_read_back_by_the_program()
    {
        using var p = Started();
        p.WriteLine("one");
        p.WriteLine("two");
        Assert.Equal("echo:one", p.Output.ReadLine());
        Assert.Equal("echo:two", p.Output.ReadLine());
        p.Kill();
    }

    [Fact]
    public void Closing_stdin_ends_the_program_and_its_pipes_end_with_it()
    {
        using var p = Started();
        p.WriteLine("last");
        p.CloseInput();
        Assert.Equal("echo:last", p.Output.ReadLine());
        Assert.Null(p.Output.ReadLine());
        Assert.Equal("bye", p.Error.ReadLine());
        p.WaitForExit();
        Assert.True(p.HasExited);
        Assert.Equal(3, p.ExitCode);
    }

    [Fact]
    public async Task WaitForExitAsync_returns_once_it_has_exited()
    {
        using var p = Started();
        p.CloseInput();
        await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(p.HasExited);
    }

    [Fact]
    public void Kill_ends_a_running_program_and_is_quiet_the_second_time()
    {
        using var p = Started();
        Assert.False(p.HasExited);
        p.Kill();
        p.WaitForExit();
        Assert.True(p.HasExited);
        p.Kill();
    }

    [Fact]
    public void Writing_after_it_has_gone_or_stdin_is_closed_throws_one_of_the_documented_exceptions()
    {
        using var p = Started();
        p.CloseInput();
        p.WaitForExit();
        Assert.True(Throws(() => p.WriteLine("late")), "a write after stdin was closed didn't throw");
    }

    static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { return true; }
    }

    [Fact]
    public void A_program_that_cannot_be_started_says_so_with_a_reason()
    {
        using var p = Launcher.Create(Missing());
        var e = Assert.Throws<AgentStartException>(p.Start);
        Assert.False(string.IsNullOrWhiteSpace(e.Message));
    }

    [Fact]
    public void Watching_its_leftovers_can_be_started_and_let_go()
    {
        using var p = Started();
        using (p.WatchLeftovers(_ => false)) { }
        p.Kill();
    }
}

public sealed class FakeAgentProcessTests : AgentProcessContract
{
    readonly FakeAgentLauncher _launcher = new();

    public FakeAgentProcessTests() =>
        _launcher.OnCreate = p =>
        {
            p.Replies = l => ["echo:" + l];
            p.ExitOnClose = 3;
        };

    protected override IAgentLauncher Launcher => _launcher;
    protected override AgentLaunch Echo() => new(FakeAgentLauncher.Echo, null, []);
    protected override AgentLaunch Missing() => new(FakeAgentLauncher.Missing, null, []);
}

public sealed class ProcessAgentProcessTests : AgentProcessContract, IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-agentproc-" + Guid.NewGuid().ToString("N"));

    protected override IAgentLauncher Launcher => new ProcessAgentLauncher();

    protected override AgentLaunch Echo()
    {
        Directory.CreateDirectory(_dir);
        var script = Path.Combine(_dir, "echo.py");
        File.WriteAllText(script, "import sys\nfor l in sys.stdin:\n    print('echo:' + l.rstrip('\\r\\n'), flush=True)\nsys.stderr.write('bye\\n')\nsys.exit(3)\n");
        var python = Environment.GetEnvironmentVariable("DARG_TEST_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        return new AgentLaunch(python, _dir, ["-u", script]);
    }

    protected override AgentLaunch Missing() => new(Path.Combine(_dir, "no-such-claude.exe"), null, []);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
