using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The leaving check from the API (LEA-0007, docs/design/leaving-check.md): <c>leaving-check</c> says what in a
/// project won't reach the other machine, and with <c>push: true</c> runs the push step (<see cref="LeavingCheck.Push"/>)
/// first. PC-only (it pushes), so it isn't in <see cref="RemoteAccess.Commands"/>.</summary>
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
        // agents and the project list on the UI thread, where they change; git off it
        var inputs = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var projects = a.Get("project") is null
                ? Projects.OrderBy(x => x == Selected ? 0 : 1).ToList()
                : [FindProject(a)];
            return projects.Select(x => (x.Config, Agents: x.Agents?.LeavingAgents() ?? [], Work: CardWorkOf(x))).ToList();
        });
        return await Task.Run(() =>
        {
            var findings = new JsonArray();
            var pushed = new JsonArray();
            foreach (var (config, agents, work) in inputs)
            {
                var cardWork = work.Select(w => new LeavingCardWork(w.Repo,
                    CardIndex.Find(config.Boards, w.Card)?.Card is { } card ? CardBranch.Of(card) : w.Card.ToLowerInvariant()));
                var state = LeavingRun.Read(config, agents, cardWork);
                List<LeavingFinding> found;
                if (push)
                {
                    var result = LeavingCheck.Push(state, config.GitHub);
                    found = result.Findings;
                    foreach (var d in result.Pushed)
                        pushed.Add(new JsonObject
                        {
                            ["project"] = config.Id, ["repo"] = d.Repo, ["branch"] = d.Branch, ["to"] = d.To, ["commits"] = d.Commits,
                        });
                }
                else found = LeavingCheck.Check(state);
                foreach (var f in found)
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
        });
    }

    /// <summary>The card agents' repos and cards, for their card branches (read off the UI thread: finding a card reads files).
    /// Another machine's agents are its own.</summary>
    static List<(string Repo, string Card)> CardWorkOf(ProjectViewModel p) =>
        (p.Agents?.Agents ?? []).Where(x => x.CardId is { Length: > 0 } && !x.OnOtherMachine)
            .Select(x => (x.Cwd, x.CardId!)).Distinct().ToList();
}
