using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The leaving check from the API (LEA-0007, docs/design/leaving-check.md): <c>leaving-check</c> says what in a
/// project won't reach the other machine, and with <c>push: true</c> runs the push step (<see cref="LeavingCheck.Push"/>)
/// first. PC-only (it pushes), so it isn't in <see cref="RemoteAccess.Commands"/>. The header's panel (LEA-0005,
/// <see cref="LeavingCheckViewModel"/>) runs the same check through <see cref="RunLeaving"/>.</summary>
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

    /// <summary>Every project, the one on screen first: the order the check lists them in.</summary>
    internal List<ProjectViewModel> LeavingOrder() => Projects.OrderBy(x => x == Selected ? 0 : 1).ToList();

    /// <summary>The leaving check on the projects <paramref name="pick"/> names (called on the UI thread, where the
    /// project list and agents change), with git read off it: each project's findings, after the push step when
    /// <paramref name="push"/> (<see cref="LeavingCheck.Push"/>), with what went in pushed. Shared by the API and the
    /// panel, so both say the same.</summary>
    internal async Task<List<LeavingProjectRun>> RunLeaving(Func<List<ProjectViewModel>> pick, bool push)
    {
        // agents and the project list on the UI thread, where they change; git off it
        var inputs = await Ui.InvokeAsync(() =>
            pick().Select(x => (Project: x, x.Config, Agents: x.Agents?.LeavingAgents() ?? [], Work: CardWorkOf(x))).ToList());
        return await Task.Run(() => inputs.Select(i =>
        {
            var config = i.Config;
            var cardWork = i.Work.Select(w => new LeavingCardWork(w.Repo,
                CardIndex.Find(Files, config.Boards, w.Card)?.Card is { } card ? CardBranch.Of(card) : w.Card.ToLowerInvariant()));
            var state = LeavingRun.Read(config, i.Agents, cardWork);
            if (!push) return new LeavingProjectRun(i.Project, LeavingCheck.Check(state), []);
            var result = LeavingCheck.Push(state, config.GitHub, Services.Hub);
            return new LeavingProjectRun(i.Project, result.Findings, result.Pushed);
        }).ToList());
    }

    /// <summary>The card agents' repos and cards, for their card branches (read off the UI thread: finding a card reads files).
    /// Another machine's agents are its own.</summary>
    static List<(string Repo, string Card)> CardWorkOf(ProjectViewModel p) =>
        (p.Agents?.Agents ?? []).Where(x => x.CardId is { Length: > 0 } && !x.OnOtherMachine)
            .Select(x => (x.Cwd, x.CardId!)).Distinct().ToList();

    // ---------------------------------------------------------------- the panel (LEA-0005)
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial LeavingCheckViewModel? LeavingPanel { get; set; }

    /// <summary>The header's Leaving check button: the panel, checking every project at once (nothing pushed until asked).</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void OpenLeaving()
    {
        LeavingPanel ??= new LeavingCheckViewModel(this);
        _ = LeavingPanel.CheckAgain();
    }

    public void CloseLeaving() => LeavingPanel = null;
}

/// <summary>One project's leaving check: its findings, and what the push step pushed (none for a check alone).</summary>
public sealed record LeavingProjectRun(ProjectViewModel Project, List<LeavingFinding> Findings, List<LeavingPushed> Pushed)
{
    public string Id => Project.Config.Id;
}
