using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    DateTime? _lastLeft;

    void RegisterCatchUpApi(DargApi api)
    {
        api.Add("catch-up", "what happened since Philip last looked, in one call: {project?, since?}. since is a date or \"yyyy-MM-dd HH:mm\"; it defaults to the last time the window was " +
                            "left (the phone sends the time it last opened this). Answers landed (cards done: project, card, title, outcome, the report's first line, at, report), " +
                            "stuck (failed or cut-off agents and paused queues, each with why), needsYou (as needs-you: each decidable from the reply alone: kind, title, detail " +
                            "and questions with their options), next (one suggested move) and text (all of it in a few lines). Read only.", CatchUpApi);
    }

    async Task<string> CatchUpApi(ApiArgs a)
    {
        var now = LocalNow;
        var since = a.Get("since") is { Length: > 0 } s
            ? SinceLooked.ParseSince(s) ?? throw new ApiError($"since \"{s}\" isn't a date: try 2027-01-01 or 2027-01-01 14:30.")
            : _lastLeft ?? now.AddHours(-24);
        var scope = await Ui.InvokeAsync(() => a.Get("project") is null ? Projects.ToList() : [FindProject(a)]);
        var stuck = await Ui.InvokeAsync(() => scope.SelectMany(StuckIn).ToList());
        var landed = await Task.Run(() => scope.SelectMany(p =>
            ReportStore.List(ReportStore.FolderFor(p.Config.Id, instanceFolder: Services.InstanceFolder), Files)
                .Where(r => SinceLooked.Landed(r, since)).Select(r => SinceLooked.LandedOf(p.Config.Id, p.Name, r))).ToList());
        var waiting = NeedsYouItem.List(JsonNode.Parse(await NeedsYouApi(a)));
        return Json(SinceLooked.Build(since, now, landed, stuck, waiting).ToJson());
    }

    static IEnumerable<SinceStuck> StuckIn(ProjectViewModel p)
    {
        foreach (var agent in p.Agents?.Agents ?? [])
        {
            if (agent.CutOff) yield return new SinceStuck(p.Config.Id, p.Name, "agent", agent.Name, "cut off mid-turn when Darg closed", agent.Id, agent.CardId);
            else if (agent.IsFailed) yield return new SinceStuck(p.Config.Id, p.Name, "agent", agent.Name, agent.StateText, agent.Id, agent.CardId);
        }
        foreach (var q in p.Queues?.All ?? [])
            if (q.Paused && q.HasRun) yield return new SinceStuck(p.Config.Id, p.Name, "queue", q.Name, q.Why ?? "paused");
    }
}
