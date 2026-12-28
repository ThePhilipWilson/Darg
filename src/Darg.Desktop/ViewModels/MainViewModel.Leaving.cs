using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    public const string LeavingCheckUsage =
        "what won't reach the other machine if Philip leaves this one now: {project?, push?}. No project: every project, the one on screen first. " +
        "Answers clean (true when nothing is left) and findings, each: project, repo (its path; an agent's folder for an agent, the .darg folder for its lines), repoName, " +
        "branch (when it is about one), kind (uncommitted, unpushed, noUpstream, noRemote, cardBranch, liveAgent, dargNotSynced, dargUncommitted, dargUnpushed; " +
        "after a push: behind, pushRejected, signIn, offline), text (the sentence to tell him) and fixableByPush (the repo's commit rule is push and it has a remote; " +
        ".darg when its branch has one). push: true first pushes what is fixable by push (each checked-out branch and card branch to its own upstream, never forced; " +
        "a card branch with none where card branches travel; .darg committed and pushed), lists what went in pushed (project, repo, branch, to, commits), " +
        "and answers what is left, a failed push as its own finding; without it nothing is pushed. Ask it when he asks whether he can leave or switch machines; push only when he asks.";

    void RegisterLeavingApi(DargApi api) => api.Add("leaving-check", LeavingCheckUsage, LeavingCheckApi);

    async Task<string> LeavingCheckApi(ApiArgs a)
    {
        var push = a.Get("push") is { } p && (p.Equals("true", StringComparison.OrdinalIgnoreCase) || p is "1" or "yes");
        var runs = await RunLeaving(() => a.Get("project") is null ? LeavingOrder() : [FindProject(a)], push);
        var findings = new JsonArray();
        var pushed = new JsonArray();
        foreach (var run in runs)
        {
            foreach (var d in run.Pushed)
                pushed.Add(new JsonObject
                {
                    ["project"] = run.Id, ["repo"] = d.Repo, ["branch"] = d.Branch, ["to"] = d.To, ["commits"] = d.Commits,
                });
            foreach (var f in run.Findings)
                findings.Add(new JsonObject
                {
                    ["project"] = f.Project, ["repo"] = f.Repo, ["repoName"] = f.Repo.Length == 0 ? "" : ProjectConfig.RepoName(f.Repo),
                    ["branch"] = f.Branch, ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(f.Kind.ToString()), ["text"] = f.Sentence,
                    ["fixableByPush"] = f.FixableByPush,
                });
        }
        var o = new JsonObject { ["clean"] = findings.Count == 0, ["findings"] = findings };
        if (push) o["pushed"] = pushed;
        return Json(o);
    }

    internal List<ProjectViewModel> LeavingOrder() => Projects.OrderBy(x => x == Selected ? 0 : 1).ToList();

    internal async Task<List<LeavingProjectRun>> RunLeaving(Func<List<ProjectViewModel>> pick, bool push)
    {
        var inputs = await Ui.InvokeAsync(() => GatherLeaving(pick));
        return await Task.Run(() => CheckLeaving(inputs, push));
    }

    List<LeavingInput> GatherLeaving(Func<List<ProjectViewModel>> pick) =>
        pick().Select(x => new LeavingInput(x, x.Config, x.Agents?.LeavingAgents() ?? [], CardWorkOf(x))).ToList();

    List<LeavingProjectRun> CheckLeaving(List<LeavingInput> inputs, bool push) => inputs.Select(i =>
    {
        var cardWork = i.Work.Select(w => new LeavingCardWork(w.Repo,
            CardIndex.Find(Files, i.Config.Boards, w.Card)?.Card is { } card ? CardBranch.Of(card) : w.Card.ToLowerInvariant()));
        var state = LeavingRun.Read(i.Config, Services.Files, i.Agents, cardWork);
        if (!push) return new LeavingProjectRun(i.Project, LeavingCheck.Check(state), []);
        var result = LeavingCheck.Push(state, i.Config.GitHub, Services.Hub);
        return new LeavingProjectRun(i.Project, result.Findings, result.Pushed);
    }).ToList();

    static List<(string Repo, string Card)> CardWorkOf(ProjectViewModel p) =>
        (p.Agents?.Agents ?? []).Where(x => x.CardId is { Length: > 0 } && !x.OnOtherMachine)
            .Select(x => (x.Cwd, x.CardId!)).Distinct().ToList();

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial LeavingCheckViewModel? LeavingPanel { get; set; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void OpenLeaving()
    {
        LeavingPanel ??= new LeavingCheckViewModel(this);
        _ = LeavingPanel.CheckAgain();
    }

    public void CloseLeaving()
    {
        var panel = LeavingPanel;
        LeavingPanel = null;
        panel?.Dismiss();
    }

    public bool LeavingOnClose { get; set; } = true;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string LeavingNote { get; set; } = "";
    partial void OnLeavingNoteChanged(string value) => OnPropertyChanged(nameof(FooterLine));

    public TimeSpan? LeavingLimit { get; set; }

    internal IReadOnlyList<LeavingAgent> LeavingAgentsNow() =>
        [.. Projects.SelectMany(p => p.Agents?.LeavingAgents() ?? [])];

    internal List<LeavingAgent> MidTurn() => [.. LeavingAgentsNow().Where(LeavingWait.Holds)];

    public TimeSpan ShutdownWait { get; set; } = TimeSpan.FromSeconds(4);

    internal async Task<List<LeavingProjectRun>> CheckBeforeClosing()
    {
        Pushing = "Checking what won't reach the other machine…";
        try { return await RunLeaving(LeavingOrder, push: true); }
        finally { Pushing = null; }
    }

    internal Task<bool> AskLeaveAnyway(List<LeavingProjectRun> runs)
    {
        var decide = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CloseLeaving();
        var panel = new LeavingCheckViewModel(this);
        panel.ShowAtClose(runs, decide);
        LeavingPanel = panel;
        if (runs.SelectMany(r => r.Findings).All(f => f.Kind == LeavingKind.LiveAgent) && MidTurn().Count > 0)
            _ = panel.WaitForTurns(LeavingLimit);
        return decide.Task;
    }

    internal void CheckAtShutdown()
    {
        try
        {
            var inputs = GatherLeaving(LeavingOrder);
            var check = Task.Run(() => CheckLeaving(inputs, push: true));
            LeavingNote = check.Wait(ShutdownWait)
                ? ShutdownLine(check.Result)
                : "Leaving check: the push didn't finish in time, so what is left isn't known.";
        }
        catch (Exception e)
        {
            LeavingNote = $"Leaving check failed: {e.InnerException?.Message ?? e.Message}";
        }
    }

    static string ShutdownLine(List<LeavingProjectRun> runs)
    {
        var left = runs.SelectMany(r => r.Findings).ToList();
        return left.Count == 0
            ? "Leaving check: everything here will be on the other machine."
            : $"Leaving check: {LeavingCheckViewModel.Count(left.Count, "thing")} won't reach the other machine. First: {left[0].Sentence}";
    }
}

internal sealed record LeavingInput(ProjectViewModel Project, ProjectConfig Config, List<LeavingAgent> Agents, List<(string Repo, string Card)> Work);

public sealed record LeavingProjectRun(ProjectViewModel Project, List<LeavingFinding> Findings, List<LeavingPushed> Pushed)
{
    public string Id => Project.Config.Id;
}
