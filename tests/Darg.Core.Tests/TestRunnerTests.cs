namespace Darg.Core.Tests;

public class TestRunnerTests
{
    static TestRunRequest Request(params string[] commands) =>
        new("proj", "Test runner page", "checking a change", [.. commands.Select((c, i) => new TestTarget($"Target{i + 1}", c))]);

    static async Task Until(TestRunner runner, Func<bool> condition, string what)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check(TestRun _) { if (condition()) tcs.TrySetResult(); }
        runner.Changed += Check;
        try
        {
            if (condition()) return;
            try { await tcs.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (TimeoutException) { throw new TimeoutException($"Timed out waiting for {what}."); }
        }
        finally { runner.Changed -= Check; }
    }

    static (TestRunner Runner, FakeProcessStarter Starter) Make(TestRunHistory? history = null)
    {
        var starter = new FakeProcessStarter();
        return (new TestRunner(starter, TimeProvider.System, history), starter);
    }

    static string CommandOf(FakeRunningProcess p) => p.Spec.RawArgs ?? string.Join(' ', p.Spec.Args ?? []);

    [Theory]
    [InlineData("  Passed Ns.Class.Method [12 ms]", TestOutput.Kind.Passed, "Ns.Class.Method")]
    [InlineData("  Failed Ns.Class.Method [3 ms]", TestOutput.Kind.Failed, "Ns.Class.Method")]
    [InlineData("  Skipped Ns.Class.Other", TestOutput.Kind.Skipped, "Ns.Class.Other")]
    [InlineData("Total tests: 40", TestOutput.Kind.Total, "")]
    [InlineData("Build started", TestOutput.Kind.None, "")]
    [InlineData("Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10, Duration: 1 s", TestOutput.Kind.Summary, "")]
    public void Output_lines_are_read_as_the_test_logger_writes_them(string line, TestOutput.Kind kind, string name)
    {
        var parsed = TestOutput.Parse(line);
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(name, parsed.Name);
    }

    [Fact]
    public async Task A_run_carries_its_origin_and_reason_and_counts_each_targets_tests()
    {
        var (runner, starter) = Make();
        starter.Script = p => { p.Say("  Passed A [1 ms]"); p.Say("  Passed B [1 ms]"); p.Say("  Failed C [2 ms]"); p.Say("  Skipped D"); p.Exit(1); };
        var run = runner.Start(Request("dotnet test"));
        await run.Completion;

        Assert.Equal("Test runner page", run.Origin);
        Assert.Equal("checking a change", run.Reason);
        var item = Assert.Single(run.Items);
        Assert.Equal((2, 1, 1), (item.Passed, item.Failed, item.Skipped));
        Assert.Equal(["C"], item.FailedNames);
        Assert.Equal(TestStatus.Failed, item.Status);
        Assert.Equal(TestRunState.Failed, run.State);
        Assert.Equal(2, run.Passed);
        Assert.Equal(1, run.Failed);
    }

    [Fact]
    public async Task Counts_and_progress_update_while_the_target_is_still_running()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("dotnet test"));
        await Until(runner, () => starter.Started.Count == 1, "the target to start");
        var p = starter.Started[0];

        p.Say("Total tests: 4");
        p.Say("  Passed A [1 ms]");
        p.Say("  Failed B [1 ms]");
        await Until(runner, () => run.Items[0].Done == 2, "two results");

        Assert.Equal(TestRunState.Running, run.State);
        Assert.Equal(TestStatus.Running, run.Items[0].Status);
        Assert.Equal((1, 1), (run.Passed, run.Failed));
        Assert.Equal(0.5, run.Fraction, 3);
        Assert.Contains(run.Items[0].Log, l => l.Contains("Passed A"));

        p.Exit(1);
        await run.Completion;
        Assert.Equal(1.0, run.Fraction);
    }

    [Fact]
    public async Task A_target_that_exits_nonzero_with_no_failed_test_still_fails_the_run()
    {
        var (runner, starter) = Make();
        starter.Script = p => { p.Say("error MSB1009: no project"); p.Exit(1); };
        var run = runner.Start(Request("dotnet test"));
        await run.Completion;
        Assert.Equal(TestStatus.Failed, run.Items[0].Status);
        Assert.Equal(TestRunState.Failed, run.State);
    }

    [Fact]
    public async Task A_target_that_cant_start_fails_and_the_run_carries_on()
    {
        var (runner, starter) = Make();
        starter.StartFails = new InvalidOperationException("no shell");
        var run = runner.Start(Request("one", "two"));
        await run.Completion;
        Assert.All(run.Items, i => Assert.Equal(TestStatus.Failed, i.Status));
        Assert.Contains(run.Items[0].Log, l => l.Contains("no shell"));
    }

    [Fact]
    public async Task Pause_holds_the_run_before_its_next_target_and_resume_goes_on()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("first", "second"));
        await Until(runner, () => starter.Started.Count == 1, "the first target");

        Assert.True(runner.Pause(run));
        Assert.Equal(TestRunState.Paused, run.State);
        starter.Started[0].Exit(0);
        await Until(runner, () => run.Items[0].Status == TestStatus.Passed, "the first target to finish");
        await Task.Yield();

        Assert.Single(starter.Started);
        Assert.Equal(TestStatus.Pending, run.Items[1].Status);
        Assert.Equal(TestRunState.Paused, run.State);

        Assert.True(runner.Resume(run));
        await Until(runner, () => starter.Started.Count == 2, "the second target after Resume");
        Assert.Equal(TestRunState.Running, run.State);
        starter.Started[1].Exit(0);
        await run.Completion;
        Assert.Equal(TestRunState.Passed, run.State);
    }

    [Fact]
    public async Task Pause_and_resume_say_no_when_they_dont_apply()
    {
        var (runner, starter) = Make();
        starter.Script = p => p.Exit(0);
        var run = runner.Start(Request("one"));
        await run.Completion;
        Assert.False(runner.Pause(run));
        Assert.False(runner.Resume(run));
    }

    [Fact]
    public async Task Skip_ends_the_running_target_and_the_run_moves_to_the_next()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("first", "second"));
        await Until(runner, () => starter.Started.Count == 1, "the first target");

        Assert.True(runner.Skip(run, run.Items[0]));
        await Until(runner, () => starter.Started.Count == 2, "the second target after the skip");

        Assert.True(starter.Started[0].KilledTree);
        Assert.Equal(TestStatus.Skipped, run.Items[0].Status);
        starter.Started[1].Exit(0);
        await run.Completion;
        Assert.Equal(TestRunState.Passed, run.State);
    }

    [Fact]
    public async Task Skip_on_a_target_not_yet_started_means_it_never_starts()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("first", "second", "third"));
        await Until(runner, () => starter.Started.Count == 1, "the first target");

        Assert.True(runner.Skip(run, run.Items[1]));
        starter.Started[0].Exit(0);
        await Until(runner, () => starter.Started.Count == 2, "the third target");
        Assert.Equal("third", CommandOf(starter.Started[1]).Replace("/c ", ""));
        starter.Started[1].Exit(0);
        await run.Completion;
        Assert.Equal(TestStatus.Skipped, run.Items[1].Status);
        Assert.Equal(TestRunState.Passed, run.State);
    }

    [Fact]
    public async Task Skip_refuses_a_target_that_already_finished()
    {
        var (runner, starter) = Make();
        starter.Script = p => p.Exit(0);
        var run = runner.Start(Request("one"));
        await run.Completion;
        Assert.False(runner.Skip(run, run.Items[0]));
    }

    [Fact]
    public async Task Cancel_ends_the_running_target_and_leaves_the_rest_unstarted()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("first", "second"));
        await Until(runner, () => starter.Started.Count == 1, "the first target");

        Assert.True(runner.Cancel(run));
        await run.Completion;

        Assert.True(starter.Started[0].KilledTree);
        Assert.Single(starter.Started);
        Assert.Equal(TestRunState.Cancelled, run.State);
        Assert.All(run.Items, i => Assert.Equal(TestStatus.Cancelled, i.Status));
        Assert.False(runner.Cancel(run));
    }

    [Fact]
    public async Task Cancel_of_a_paused_run_ends_it()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("first", "second"));
        await Until(runner, () => starter.Started.Count == 1, "the first target");
        runner.Pause(run);
        starter.Started[0].Exit(0);
        await Until(runner, () => run.Items[0].IsFinished, "the first target to finish");

        runner.Cancel(run);
        await run.Completion;

        Assert.Equal(TestRunState.Cancelled, run.State);
        Assert.Single(starter.Started);
    }

    [Fact]
    public async Task Restart_starts_the_run_over_from_its_first_target_with_clean_counts()
    {
        var (runner, starter) = Make();
        var run = runner.Start(Request("first", "second"));
        await Until(runner, () => starter.Started.Count == 1, "the first target");
        starter.Started[0].Say("  Passed A [1 ms]");
        await Until(runner, () => run.Passed == 1, "a pass");

        Assert.True(runner.Restart(run));
        await Until(runner, () => starter.Started.Count == 2, "the first target again");

        Assert.True(starter.Started[0].KilledTree);
        Assert.Equal(2, run.Attempt);
        Assert.Equal(0, run.Passed);
        Assert.Equal(TestRunState.Running, run.State);
        Assert.Equal("first", CommandOf(starter.Started[1]).Replace("/c ", ""));

        starter.Started[1].Say("  Passed A [1 ms]");
        starter.Started[1].Exit(0);
        await Until(runner, () => starter.Started.Count == 3, "the second target");
        starter.Started[2].Exit(0);
        await run.Completion;
        Assert.Equal(TestRunState.Passed, run.State);
        Assert.Equal(1, run.Passed);
    }

    [Fact]
    public async Task Restart_of_a_finished_run_runs_it_again()
    {
        var (runner, starter) = Make();
        starter.Script = p => p.Exit(1);
        var run = runner.Start(Request("one"));
        await run.Completion;
        Assert.Equal(TestRunState.Failed, run.State);

        starter.Script = p => { p.Say("  Passed A"); p.Exit(0); };
        runner.Restart(run);
        await run.Completion;
        Assert.Equal(TestRunState.Passed, run.State);
        Assert.Equal(2, run.Attempt);
    }

    [Fact]
    public async Task Rerun_failed_makes_a_new_run_of_only_the_failed_targets_naming_its_source()
    {
        var (runner, starter) = Make();
        starter.Script = p => p.Exit(CommandOf(p).Contains("bad") ? 1 : 0);
        var run = runner.Start(Request("good", "bad"));
        await run.Completion;

        var again = runner.RerunFailed(run);
        await again.Completion;

        Assert.NotEqual(run.Id, again.Id);
        var item = Assert.Single(again.Items);
        Assert.Equal("Target2", item.Name);
        Assert.Equal($"Rerun of {run.Id}", again.Origin);
        Assert.Contains("checking a change", again.Reason);
    }

    [Fact]
    public async Task Rerun_failed_refuses_a_run_with_nothing_failed()
    {
        var (runner, starter) = Make();
        starter.Script = p => p.Exit(0);
        var run = runner.Start(Request("good"));
        await run.Completion;
        Assert.Throws<InvalidOperationException>(() => runner.RerunFailed(run));
    }

    [Fact]
    public void A_run_with_no_command_is_refused()
    {
        var (runner, _) = Make();
        Assert.Throws<InvalidOperationException>(() => runner.Start(new("proj", "x", "y", [])));
        Assert.Throws<InvalidOperationException>(() => runner.Start(new("proj", "x", "y", [new("a", "  ")])));
    }

    [Fact]
    public async Task A_finished_run_is_kept_in_the_history_and_can_be_rerun_from_it()
    {
        var files = new MemoryFileStore();
        var history = new TestRunHistory(files, @"C:\inst\test-runs\proj.json");
        var (runner, starter) = Make(history);
        starter.Script = p => { p.Say("  Failed Broken [2 ms]"); p.Exit(1); };
        var run = runner.Start(Request("dotnet test"));
        await run.Completion;

        var past = Assert.Single(runner.Past);
        Assert.Equal(run.Id, past.Id);
        Assert.Equal("Test runner page", past.Origin);
        Assert.Equal("Failed", past.State);
        Assert.Equal(1, past.Failed);
        Assert.Contains(past.Items[0].Log, l => l.Contains("Broken"));

        var (second, _) = Make(new TestRunHistory(files, @"C:\inst\test-runs\proj.json"));
        Assert.Equal(run.Id, Assert.Single(second.Past).Id);
        var again = second.RerunFailed(second.Past[0]);
        Assert.Equal($"Rerun of {run.Id}", again.Origin);
    }

    [Fact]
    public async Task The_history_keeps_only_the_newest_fifty()
    {
        var history = new TestRunHistory(new MemoryFileStore(), @"C:\inst\test-runs\proj.json");
        for (var i = 0; i < TestRunHistory.Keep + 5; i++)
            history.Add(new($"T{i}", "proj", "o", "r", new DateTime(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 30, 9, 1, 0, DateTimeKind.Utc), "Passed", 1, []));
        var all = history.Load();
        Assert.Equal(TestRunHistory.Keep, all.Count);
        Assert.Equal($"T{TestRunHistory.Keep + 4}", all[0].Id);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_target_logs_only_its_last_lines()
    {
        var (runner, starter) = Make();
        starter.Script = p => { for (var i = 0; i < TestItem.LogCap + 10; i++) p.Say($"line {i}"); p.Exit(0); };
        var run = runner.Start(Request("noisy"));
        await run.Completion;
        var log = run.Items[0].Log;
        Assert.Equal(TestItem.LogCap, log.Count);
        Assert.Equal("line 10", log[0]);
    }

    [Fact]
    public async Task A_new_runner_numbers_its_runs_past_the_ones_in_the_history()
    {
        var files = new MemoryFileStore();
        var history = new TestRunHistory(files, @"C:\inst\test-runs\proj.json");
        var (first, starter) = Make(history);
        starter.Script = p => p.Exit(0);
        await first.Start(Request("one")).Completion;
        await first.Start(Request("two")).Completion;

        var (second, secondStarter) = Make(new TestRunHistory(files, @"C:\inst\test-runs\proj.json"));
        secondStarter.Script = p => p.Exit(0);
        var run = second.Start(Request("three"));
        await run.Completion;

        Assert.Equal("T3", run.Id);
        Assert.Equal(["T3", "T2", "T1"], second.Past.Select(r => r.Id));
    }

    [Theory]
    [InlineData("dotnet test", true)]
    [InlineData("dotnet test src/X.csproj --filter Foo", true)]
    [InlineData("dotnet build; dotnet test -c Release", true)]
    [InlineData("pwsh -File tools/test.ps1 -Area sync", true)]
    [InlineData("pwsh -File tools\\test.ps1 -Changed", true)]
    [InlineData("./test.sh", true)]
    [InlineData("pytest -q", true)]
    [InlineData("python -m pytest tests", true)]
    [InlineData("npm run test", true)]
    [InlineData("cargo test --all", true)]
    [InlineData("go test ./...", true)]
    [InlineData("dotnet build", false)]
    [InlineData("git status", false)]
    [InlineData("Get-Content latest-test-results.txt", false)]
    [InlineData("echo contest", false)]
    [InlineData("", false)]
    public void An_agents_own_test_commands_are_told_from_other_shell_commands(string command, bool isTest) =>
        Assert.Equal(isTest, TestRunner.IsTestCommand(command));

    [Fact]
    public void A_watched_run_shows_an_outside_command_and_starts_nothing()
    {
        var (runner, starter) = Make();
        var run = runner.Watch(new TestRunRequest("proj", "Agent x", "its own shell", [new TestTarget("t", "dotnet test")]));
        Assert.Equal(TestRunState.Running, run.State);
        Assert.Equal(TestStatus.Running, run.Items[0].Status);

        runner.Feed(run, "Total tests: 2\n  Passed A [1 ms]\n  Failed B [1 ms]");
        runner.Settle(run, failed: true);

        Assert.Equal(TestRunState.Failed, run.State);
        Assert.Equal((1, 1), (run.Passed, run.Failed));
        Assert.Equal(["B"], run.Items[0].FailedNames);
        Assert.Empty(starter.Started);
        Assert.False(runner.Pause(run));
    }

    [Fact]
    public void Cancelling_a_watched_run_ends_it_without_a_process()
    {
        var (runner, _) = Make();
        var run = runner.Watch(new TestRunRequest("proj", "Agent x", "its own shell", [new TestTarget("t", "dotnet test")]));
        Assert.True(runner.Cancel(run));
        Assert.Equal(TestRunState.Cancelled, run.State);
    }
}