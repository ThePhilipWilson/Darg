using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    public const string TestRunUsage =
        "start a run on a project's Test runner page (WOR-0589): {project, command or commands: [..], reason, origin?}. Each command is one target, run one after the other " +
        "in the project's working folder; \"Name => command\" names it. reason says why the run is made and origin where it comes from (default API); both show on the page. " +
        "Answers the run's id (T1, T2…). Read it with test-runs, steer it with test-control.";

    public const string TestRunsUsage =
        "the runs on a project's Test runner page, as the page shows them (WOR-0589): {project}. Each: id, state, origin, reason, passed, failed, targets done, and per target its status and counts.";

    public const string TestControlUsage =
        "steer a run on the Test runner page (WOR-0589): {project, run, action: pause|resume|restart|cancel|skip|rerun-failed, test?}. pause holds the run before its next target " +
        "(the one running finishes), resume goes on, restart starts it over, cancel ends it, skip (with test, a target's name) ends or drops that target, rerun-failed makes a new run of the failed targets.";

    void RegisterTestRunnerApi(DargApi api)
    {
        api.Add("test-run", TestRunUsage, a => Ui.InvokeAsync(() =>
        {
            var page = FindProject(a).TestRunner;
            var targets = a.List("commands").Count > 0 ? TestRunnerViewModel.Parse(string.Join('\n', a.List("commands"))) : TestRunnerViewModel.Parse(a.Need("command"));
            try
            {
                var run = page.Start(a.Get("origin") ?? "API", a.Get("reason") ?? "no reason given", targets);
                page.Refresh();
                return $"Started {run.Id} with {targets.Count} target(s).";
            }
            catch (InvalidOperationException e) { throw new ApiError(e.Message); }
        }));
        api.Add("test-runs", TestRunsUsage, a => Ui.InvokeAsync(() =>
        {
            var page = FindProject(a).TestRunner;
            return Json(new System.Text.Json.Nodes.JsonArray([.. page.Runner.Runs.Select(r => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = r.Id, ["state"] = r.State.ToString(), ["origin"] = r.Origin, ["reason"] = r.Reason, ["passed"] = r.Passed, ["failed"] = r.Failed,
                ["targetsDone"] = r.FinishedItems, ["targets"] = r.Items.Count, ["attempt"] = r.Attempt,
                ["tests"] = new System.Text.Json.Nodes.JsonArray([.. r.Items.Select(i => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                    { ["name"] = i.Name, ["status"] = i.Status.ToString(), ["passed"] = i.Passed, ["failed"] = i.Failed, ["skipped"] = i.Skipped })]),
            })]));
        }));
        api.Add("test-control", TestControlUsage, a => Ui.InvokeAsync(() =>
        {
            var page = FindProject(a).TestRunner;
            var id = a.Need("run");
            var run = page.Runner.Find(id) ?? throw new ApiError($"No run {id} on this page.");
            var runner = page.Runner;
            string said;
            switch (a.Need("action").ToLowerInvariant())
            {
                case "pause": said = runner.Pause(run) ? "paused" : "not running, so not paused"; break;
                case "resume": said = runner.Resume(run) ? "resumed" : "not paused"; break;
                case "restart": runner.Restart(run); said = "started over"; break;
                case "cancel": said = runner.Cancel(run) ? "cancelled" : "already finished"; break;
                case "skip":
                    var name = a.Need("test");
                    var item = run.Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) ?? throw new ApiError($"{id} has no target \"{name}\".");
                    said = runner.Skip(run, item) ? $"skipped {item.Name}" : $"{item.Name} had already finished";
                    break;
                case "rerun-failed":
                    try { said = $"started {runner.RerunFailed(run).Id}"; }
                    catch (InvalidOperationException e) { throw new ApiError(e.Message); }
                    break;
                default: throw new ApiError("action is pause, resume, restart, cancel, skip or rerun-failed.");
            }
            page.Refresh();
            return $"{id}: {said}.";
        }));
    }
}
