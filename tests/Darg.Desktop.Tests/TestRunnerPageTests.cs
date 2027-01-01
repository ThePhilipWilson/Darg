using Avalonia.Headless.XUnit;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class TestRunnerPageTests
{
    static List<FakeRunningProcess> Targets(DargApp app) =>
        [.. app.Processes.Started.Where(p => p.Spec.Program is "cmd.exe" or "/bin/sh")];

    static async Task<(TestRunnerViewModel Page, TestRunRow Row)> StartTwo(DargApp app)
    {
        await app.Start();
        await app.Api("show", new { project = "proj", section = "TestRunner" });
        var answer = await app.Api("test-run", new { project = "proj", commands = new[] { "One => dotnet test one", "Two => dotnet test two" }, reason = "checking the page", origin = "QA agent" });
        Assert.Contains("Started T1", answer);
        var page = app.Project.TestRunner;
        await app.Until(() => page.Runs.Count == 1 && Targets(app).Count == 1, "the run and its first target");
        return (page, page.Runs[0]);
    }

    [AvaloniaFact]
    public async Task A_run_started_from_the_api_shows_its_origin_reason_and_live_counts()
    {
        using var app = DargApp.Make();
        var (page, row) = await StartTwo(app);

        Assert.Equal(Section.TestRunner, app.Project.Section);
        Assert.Equal("QA agent", row.Origin);
        Assert.Equal("checking the page", row.Reason);
        Assert.Equal("Running", row.State);

        var first = Targets(app)[0];
        first.Say("Total tests: 4");
        first.Say("  Passed A [1 ms]");
        first.Say("  Passed B [1 ms]");
        first.Say("  Failed C [1 ms]");
        await app.Until(() => row.Passed == 2 && row.Failed == 1, "live counts on the page");

        page.SelectedRun = row;
        await app.Until(() => page.ShownItems.Count == 2, "the targets listed");
        Assert.Equal("2 passed · 1 failed", page.ShownItems[0].Counts);
        Assert.InRange(row.Percent, 1, 99);

        page.SelectedItem = page.ShownItems[0];
        await app.Until(() => page.LogText.Contains("Failed C"), "the target's log");

        page.StatusFilter = "Failed";
        await app.Until(() => page.ShownItems.Count == 0, "the filter to hide targets that aren't failed yet");
        first.Exit(1);
        await app.Until(() => page.ShownItems.Count == 1 && page.ShownItems[0].Name == "One", "the filter to show the failed target");
        app.Shot("test-runner-live");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_test_command_an_agent_runs_in_its_own_shell_shows_on_the_page_with_its_origin_reason_and_counts()
    {
        using var app = DargApp.Make();
        var card = app.Card("FAKE_OWNRUN check it", "To Do");
        await app.Start();
        using var turn = new MemoryClaude(app).Hold();
        var page = app.Project.TestRunner;
        Assert.Empty(page.Runs);

        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        var started = await app.Api("work-on", new { project = "proj", card = card.Id });
        await app.Until(() => app.Agents.ForCard(card.Id) is not null, "the card's agent: " + started);
        var agent = app.Agents.ForCard(card.Id)!;
        await app.Until(() => page.Runs.Count == 1 && page.Runs[0].State == "Failed", "the agent's own test run on the page");

        var row = page.Runs[0];
        Assert.Equal($"Agent {agent.Name}", row.Origin);
        Assert.Equal("Run the sync tests", row.Reason);
        Assert.Equal("2 passed · 1 failed", row.Counts);
        Assert.Empty(app.Processes.Started.Where(p => p.Spec.Program is "cmd.exe" or "/bin/sh"));

        var listed = await app.Api("test-runs", new { project = "proj" });
        Assert.Contains("Run the sync tests", listed);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Pause_holds_the_run_resume_goes_on_and_skip_drops_a_target()
    {
        using var app = DargApp.Make();
        var (page, row) = await StartTwo(app);
        page.SelectedRun = row;

        page.PauseCommand.Execute(row);
        await app.Until(() => row.State == "Paused" && !row.CanPause && row.CanResume, "Paused");
        Targets(app)[0].Exit(0);
        await app.Until(() => page.ShownItems[0].Status == "Passed", "the first target to finish");
        Assert.Single(Targets(app));

        page.ResumeCommand.Execute(row);
        await app.Until(() => Targets(app).Count == 2 && row.State == "Running", "the second target after Resume");

        page.SkipCommand.Execute(page.ShownItems[1]);
        await app.Until(() => row.State == "Passed" && page.ShownItems[1].Status == "Skipped", "the skipped target to end the run");
        Assert.True(Targets(app)[1].KilledTree);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Restart_cancel_and_rerun_failed_change_the_run_and_it_lands_in_the_history()
    {
        using var app = DargApp.Make();
        var (page, row) = await StartTwo(app);
        page.SelectedRun = row;

        page.RestartCommand.Execute(row);
        await app.Until(() => Targets(app).Count == 2, "the first target started again");
        Assert.Contains("attempt 2", row.StateLine);

        Targets(app)[1].Exit(1);
        await app.Until(() => Targets(app).Count == 3, "the second target");
        page.CancelCommand.Execute(row);
        await app.Until(() => row.State == "Cancelled", "Cancelled");
        Assert.True(Targets(app)[2].KilledTree);
        Assert.All(Targets(app), p => Assert.True(p.HasExited));

        page.RerunFailedCommand.Execute(row);
        await app.Until(() => page.Runs.Count == 2 && page.Runs[0].Origin == "Rerun of T1", "a run of the target that failed");

        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Rerun_failed_runs_only_the_failed_target_and_the_run_is_kept_on_disk()
    {
        using var app = DargApp.Make();
        await app.Start();
        app.Processes.Script = p => p.Exit(p.Spec.RawArgs!.Contains("bad", StringComparison.Ordinal) ? 1 : 0);
        await app.Api("test-run", new { project = "proj", commands = new[] { "good", "bad" }, reason = "history", origin = "hook" });
        var page = app.Project.TestRunner;
        await app.Until(() => page.Runs.Count == 1 && page.Runs[0].State == "Failed", "a failed run");
        await app.Until(() => page.Runner.Past.Count == 1, "the run kept in the history");

        page.RerunFailedCommand.Execute(page.Runs[0]);
        await app.Until(() => page.Runs.Count == 2 && page.Runs[0].Origin == "Rerun of T1", "the rerun of the failed target");
        Assert.Single(page.Runs[0].Items);
        Assert.Equal("", app.Crashes());
    }
}