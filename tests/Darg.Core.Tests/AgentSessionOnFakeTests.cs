using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0492: <see cref="AgentSession"/> on an in-memory process: the session's own work (what it writes to stdin,
/// what it makes of stdout, how it ends) with no child, so it answers at once and alone.</summary>
public sealed class AgentSessionOnFakeTests
{
    static (AgentSession Session, FakeAgentLauncher Launcher, FakeAgentProcess Process) Run(Action<FakeAgentProcess>? script = null)
    {
        var launcher = new FakeAgentLauncher { OnCreate = script };
        var s = AgentSession.Run(new AgentLaunch("fake-claude", null, ["-p"]), launcher: launcher);
        return (s, launcher, launcher.Made[0]);
    }

    static async Task<T> Next<T>(TaskCompletionSource<AgentEvent> seen) where T : AgentEvent =>
        Assert.IsType<T>(await seen.Task.WaitAsync(TimeSpan.FromSeconds(30)));

    [Fact]
    public async Task What_the_session_is_sent_is_written_to_stdin_in_order_after_initialize()
    {
        var (s, _, p) = Run();
        await using var _ = s;
        s.Send("hello");
        s.Interrupt();
        Assert.True(await s.Starting.WaitAsync(TimeSpan.FromSeconds(30)));
        await Until(() => p.Written.Count == 3);
        Assert.Contains("\"initialize\"", p.Written[0]);
        Assert.Contains("hello", p.Written[1]);
        Assert.Contains("\"interrupt\"", p.Written[2]);
        Assert.True(p.Watched);
    }

    [Fact]
    public async Task A_stdout_line_becomes_an_event_and_the_exit_is_said_with_its_stderr()
    {
        var (s, _, p) = Run();
        await using var _ = s;
        var started = new TaskCompletionSource<AgentEvent>();
        var exited = new TaskCompletionSource<AgentEvent>();
        s.Event += e => { if (e is SessionStarted) started.TrySetResult(e); if (e is SessionExited) exited.TrySetResult(e); };
        p.Say("""{"type":"system","subtype":"init","session_id":"abc","model":"m","cwd":"c"}""");
        Assert.Equal("abc", (await Next<SessionStarted>(started)).SessionId);
        Assert.Equal("abc", s.SessionId);
        p.SayError("it broke");
        p.Exit(1);
        var e = await Next<SessionExited>(exited);
        Assert.Equal(1, e.ExitCode);
        Assert.Contains("it broke", e.Stderr);
    }

    [Fact]
    public async Task A_start_that_fails_is_said_as_an_exit_with_no_process_left_running()
    {
        var launcher = new FakeAgentLauncher();
        var s = AgentSession.Run(new AgentLaunch(FakeAgentLauncher.Missing, null, []), launcher: launcher);
        Assert.False(await s.Starting.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(s.Running);
        var seen = new TaskCompletionSource<AgentEvent>();
        s.Event += e => seen.TrySetResult(e); // late: told at once
        var exited = await Next<SessionExited>(seen);
        Assert.Equal(-1, exited.ExitCode);
        Assert.StartsWith("Couldn't start Claude:", exited.Stderr);
        await s.DisposeAsync();
    }

    /// <summary>WOR-0416: a claude Windows couldn't start (an exit code outside 0 to 255 and nothing said) is started
    /// again, and the new process is sent every line the dead one was.</summary>
    [Fact]
    public async Task A_process_that_died_before_it_ran_is_started_again_and_sent_what_the_first_was()
    {
        var (s, launcher, first) = Run();
        await using var _ = s;
        s.Send("carry me");
        Assert.True(await s.Starting.WaitAsync(TimeSpan.FromSeconds(30)));
        await Until(() => first.Written.Count == 2);
        first.Exit(unchecked((int)0xC0000142));
        await Until(() => launcher.Made.Count == 2, seconds: 30);
        var second = launcher.Made[1];
        await Until(() => second.Written.Count == 2, seconds: 30);
        Assert.Equal(first.Written, second.Written);
        Assert.Equal(first.Launch, second.Launch);
    }

    [Fact]
    public async Task Disposing_closes_stdin_once_what_was_sent_is_written()
    {
        var (s, _, p) = Run(p => p.ExitOnClose = 0);
        s.Send("last words");
        await s.DisposeAsync();
        Assert.True(p.InputClosed);
        Assert.Contains("last words", p.Written[^1]);
    }

    [Fact]
    public async Task The_launcher_says_where_claude_is_and_a_missing_claude_is_an_error_not_a_start()
    {
        var launcher = new FakeAgentLauncher { Claude = null };
        Assert.Throws<FileNotFoundException>(() => AgentSession.Start(".", launcher: launcher));
        launcher.Claude = "fake-claude";
        await using var s = AgentSession.Start(".", "haiku", ["--x"], apiUrl: "http://a/b", launcher: launcher);
        var launch = launcher.Made[0].Launch;
        Assert.Equal("fake-claude", launch.FileName);
        Assert.Equal(".", launch.WorkingDirectory);
        Assert.Contains("--permission-prompt-tool", launch.Args);
        Assert.Equal("haiku", launch.Args[launch.Args.ToList().IndexOf("--model") + 1]);
        Assert.Equal("--x", launch.Args[^1]);
        Assert.Equal("http://a/b", launch.Env!["DARG_API"]);
        Assert.True(launch.OnSharedConsole);
        Assert.True(launch.NoBuildNodeReuse);
    }

    [Fact]
    public async Task Haiku_asks_through_the_launcher_and_reads_the_result_line()
    {
        var launcher = new FakeAgentLauncher
        {
            // claude answers once it has the whole prompt
            OnCreate = p => p.OnInputClosed = q => { q.Say("""{"type":"result","is_error":false,"result":"42"}"""); q.Exit(0); },
        };
        Assert.Equal("42", await Haiku.Ask("what", TimeSpan.FromSeconds(30), launcher));
        var p = launcher.Made[0];
        Assert.Contains("what", p.Written);
        Assert.Equal(Haiku.Args, p.Launch.Args);

        var none = new FakeAgentLauncher { Claude = null };
        Assert.Null(await Haiku.Ask("what", TimeSpan.FromSeconds(30), none));

        var failing = new FakeAgentLauncher { OnCreate = p => p.OnInputClosed = q => { q.Say("""{"type":"result","is_error":true,"result":"no"}"""); q.Exit(0); } };
        Assert.Null(await Haiku.Ask("what", TimeSpan.FromSeconds(30), failing));
    }

    static async Task Until(Func<bool> condition, int seconds = 15)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("the condition never held");
            await Task.Delay(10);
        }
    }
}
