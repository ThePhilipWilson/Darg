using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class LeavingCheckViewModel : ObservableObject
{
    readonly MainViewModel _main;

    public LeavingCheckViewModel(MainViewModel main, TimeProvider? clock = null)
    {
        _main = main;
        _clock = clock ?? TimeProvider.System;
    }
    readonly TimeProvider _clock;

    public ObservableCollection<LeavingProjectGroup> Groups { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title)), NotifyCanExecuteChangedFor(nameof(CheckAgainCommand), nameof(PushCommand))]
    public partial bool Busy { get; set; }

    [ObservableProperty] public partial string Status { get; set; } = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPushed))] public partial string PushedNote { get; set; } = "";
    public bool HasPushed => PushedNote.Length > 0;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPushProblem))] public partial string PushProblem { get; set; } = "";
    public bool HasPushProblem => PushProblem.Length > 0;

    [ObservableProperty] public partial bool Clean { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PushLabel)), NotifyCanExecuteChangedFor(nameof(PushCommand))]
    public partial int Fixable { get; set; }

    [ObservableProperty] public partial string CleanProjects { get; set; } = "";

    [ObservableProperty] public partial bool AtClose { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWaitNote))] public partial string WaitNote { get; set; } = "";
    public bool HasWaitNote => WaitNote.Length > 0;

    TaskCompletionSource<bool>? _decide;
    Action? _stopWaiting;

    internal async Task WaitForTurns(TimeSpan? limit)
    {
        using var stop = new CancellationTokenSource();
        _stopWaiting = stop.Cancel;
        try
        {
        while (_decide is not null && !stop.IsCancellationRequested && _main.MidTurn().Count > 0)
        {
            WaitNote = Waiting(_main.MidTurn(), limit);
            var result = await LeavingWait.Run(_main.LeavingAgentsNow, limit, stop.Token, next => WaitNote = Waiting([.. next.Where(LeavingWait.Holds)], limit), _clock);
            if (result.Stopped || _decide is null) break;
            if (result.GaveUp) { WaitNote = result.Sentence ?? ""; return; }
            WaitNote = "Their turns ended; checking again…";
            Busy = true;
            try { Present(await _main.RunLeaving(_main.LeavingOrder, push: true), pushed: true); }
            catch (Exception e) { Status = $"The check failed: {e.Message}"; return; }
            finally { Busy = false; }
            if (!Groups.All(g => g.Rows.All(r => r.Finding.Kind == LeavingKind.LiveAgent))) break;
        }
        WaitNote = "";
        }
        finally { _stopWaiting = null; }
    }

    static string Waiting(IReadOnlyList<LeavingAgent> working, TimeSpan? limit) =>
        $"Waiting for {(working.Count == 1 ? working[0].Name : Count(working.Count, "agent"))} to finish {(working.Count == 1 ? "its" : "their")} turn, "
        + $"up to {LeavingWait.Say(limit ?? LeavingWait.Limit)}; Darg closes by itself when {(working.Count == 1 ? "it does" : "they do")}.";

    public string Title => Busy ? "Leaving check · checking…" : "Leaving check";
    public string PushLabel => Fixable > 0 ? $"⇡ Push what Darg may ({Fixable})" : "⇡ Push what Darg may";

    [RelayCommand(CanExecute = nameof(Idle))]
    public Task CheckAgain() => Run(push: false);

    [RelayCommand(CanExecute = nameof(CanPush))]
    public Task Push() => Run(push: true);

    [RelayCommand] void Close() => _main.CloseLeaving();

    [RelayCommand] void LeaveAnyway() => Decide(leave: true);

    [RelayCommand] void StayOpen() => Decide(leave: false);

    internal void Dismiss() => Decide(leave: false);

    internal void ShowAtClose(List<LeavingProjectRun> runs, TaskCompletionSource<bool> decide)
    {
        _decide = decide;
        AtClose = true;
        Present(runs, pushed: true);
    }

    void Decide(bool leave)
    {
        var decide = _decide;
        if (decide is null) return;
        _decide = null;
        _stopWaiting?.Invoke();
        AtClose = false;
        _main.CloseLeaving();
        decide.TrySetResult(leave);
    }

    bool Idle() => !Busy;
    bool CanPush() => !Busy && Fixable > 0;

    async Task Run(bool push)
    {
        if (Busy) return;
        Busy = true;
        Status = push ? "Pushing what the commit rules let Darg push…" : "Checking every project…";
        PushProblem = "";
        try
        {
            var runs = await _main.RunLeaving(_main.LeavingOrder, push);
            Present(runs, push);
        }
        catch (Exception e)
        {
            Status = $"The check failed: {e.Message}";
        }
        finally { Busy = false; }
    }

    void Present(List<LeavingProjectRun> runs, bool pushed)
    {
        Show(runs);
        if (pushed) NotePushed(runs);
        if (_decide is not null && Clean) Decide(leave: true);
    }

    void Show(List<LeavingProjectRun> runs)
    {
        Groups.Clear();
        foreach (var run in runs.Where(r => r.Findings.Count > 0))
            Groups.Add(new LeavingProjectGroup(run.Project.Name,
                run.Findings.Select(f => new LeavingRowViewModel(_main, run.Project, f)).ToList()));
        var count = runs.Sum(r => r.Findings.Count);
        Fixable = runs.Sum(r => r.Findings.Count(f => f.FixableByPush));
        Clean = count == 0;
        var clean = runs.Where(r => r.Findings.Count == 0).Select(r => r.Project.Name).ToList();
        CleanProjects = Clean || clean.Count == 0 ? "" : $"Nothing left in {string.Join(", ", clean)}.";
        Status = Clean
            ? $"Checked {_clock.GetLocalNow():HH:mm}: nothing here would be missing on the other machine."
            : $"Checked {_clock.GetLocalNow():HH:mm}: {Count(count, "thing")} won't reach the other machine"
              + (Fixable > 0 ? $", {Fixable} of them fixable by a push." : ".");
    }

    void NotePushed(List<LeavingProjectRun> runs)
    {
        var sent = runs.SelectMany(r => r.Pushed.Select(p => (r.Project, p))).ToList();
        if (sent.Count == 0)
        {
            PushProblem = "Nothing was pushed" + (runs.Any(r => r.Findings.Any(IsPushFailure)) ? ": the lines below say why." : ".");
            return;
        }
        var lines = sent.Select(x =>
            $"{(x.p.Repo.Length == 0 ? x.Project.Name : ProjectConfig.RepoName(x.p.Repo))} {x.p.Branch} → {x.p.To}, {Count(x.p.Commits, "commit")}");
        PushedNote = $"Pushed just now ({_clock.GetLocalNow():HH:mm}): {string.Join("; ", lines)}.";
    }

    static bool IsPushFailure(LeavingFinding f) =>
        f.Kind is LeavingKind.Behind or LeavingKind.PushRejected or LeavingKind.SignIn or LeavingKind.Offline;

    internal static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
}

public sealed class LeavingProjectGroup(string name, List<LeavingRowViewModel> rows)
{
    public string Name { get; } = name;
    public List<LeavingRowViewModel> Rows { get; } = rows;
    public string Heading => $"{Name} · {LeavingCheckViewModel.Count(Rows.Count, "thing")} left";
}

public partial class LeavingRowViewModel : ObservableObject
{
    readonly MainViewModel _main;
    readonly ProjectViewModel _project;

    public LeavingRowViewModel(MainViewModel main, ProjectViewModel project, LeavingFinding finding)
    {
        _main = main;
        _project = project;
        Finding = finding;
        var agent = finding.Agent is { } id ? project.Agents?.Find(id) : null;
        var where = finding.Kind == LeavingKind.LiveAgent
            ? agent?.Name ?? "an agent"
            : string.Join(" · ", new[] { RepoLabel(finding), finding.Branch }.Where(x => !string.IsNullOrEmpty(x)));
        What = where.Length == 0 ? KindLabel(finding.Kind) : $"{KindLabel(finding.Kind)} · {where}";
        Remedy = RemedyFor(finding);
        (GoLabel, _go) = finding switch
        {
            { Kind: LeavingKind.LiveAgent } when agent is not null => ("Open agent", () => ShowAgent(agent)),
            { Kind: LeavingKind.DargNotSynced or LeavingKind.DargUncommitted or LeavingKind.DargUnpushed } => ("", null),
            { Repo.Length: > 0 } when project.Code is not null => ("Open code", ShowCode),
            _ => ("", (Action?)null),
        };
    }

    readonly Action? _go;

    public LeavingFinding Finding { get; }
    public string What { get; }
    public string Sentence => Finding.Sentence;
    public string Remedy { get; }
    public bool Fixable => Finding.FixableByPush;
    public bool Failed => Finding.Kind is LeavingKind.Behind or LeavingKind.PushRejected or LeavingKind.SignIn or LeavingKind.Offline;
    public string GoLabel { get; }
    public bool CanGo => _go is not null;

    [RelayCommand] void Go() => _go?.Invoke();

    void ShowCode()
    {
        _main.CloseLeaving();
        _main.Selected = _project;
        _project.OpenCommand.Execute(nameof(Section.Code));
    }

    void ShowAgent(AgentViewModel agent)
    {
        _main.CloseLeaving();
        _main.Selected = _project;
        _project.OpenCommand.Execute(nameof(Section.Agents));
        if (_project.Agents is { } agents) agents.Selected = agent;
    }

    static string RepoLabel(LeavingFinding f) =>
        f.Repo.Length == 0 ? "" : f.Kind is LeavingKind.DargNotSynced or LeavingKind.DargUncommitted or LeavingKind.DargUnpushed ? "" : ProjectConfig.RepoName(f.Repo);

    public static string KindLabel(LeavingKind kind) => kind switch
    {
        LeavingKind.Uncommitted => "Uncommitted files",
        LeavingKind.Unpushed => "Commits not pushed",
        LeavingKind.NoUpstream => "Branch tracking no remote",
        LeavingKind.NoRemote => "Repo with no remote",
        LeavingKind.CardBranch => "Card branch not pushed",
        LeavingKind.LiveAgent => "Agent still running",
        LeavingKind.DargNotSynced => ".darg not synced",
        LeavingKind.DargUncommitted => ".darg changes not committed",
        LeavingKind.DargUnpushed => ".darg commits not pushed",
        LeavingKind.Behind => "Push refused: behind its remote",
        LeavingKind.PushRejected => "Push refused",
        LeavingKind.SignIn => "Push couldn't sign in",
        LeavingKind.Offline => "Push got no answer",
        _ => kind.ToString(),
    };

    public static string RemedyFor(LeavingFinding f) => f.Kind switch
    {
        LeavingKind.Unpushed or LeavingKind.CardBranch when f.FixableByPush => "⇡ Push sends it: the commit rule here is push.",
        LeavingKind.Unpushed or LeavingKind.CardBranch => "Push it yourself, or make the folder's commit rule push in Setup so Darg can.",
        LeavingKind.Uncommitted => "Commit and push it yourself, or leave it here: Darg never commits code for you.",
        LeavingKind.NoUpstream => "Push the branch yourself with an upstream (git push -u); Darg pushes only to a branch's own upstream.",
        LeavingKind.NoRemote => "Add a remote, or take the repo's commit rule out in Setup if it is meant to stay here.",
        LeavingKind.LiveAgent => "Let it finish, or open it to see where it is; leaving anyway ends its turn.",
        LeavingKind.DargNotSynced => "Sync now in the footer puts .darg on a branch of its own that travels.",
        LeavingKind.DargUncommitted or LeavingKind.DargUnpushed when f.FixableByPush => "⇡ Push commits and pushes it.",
        LeavingKind.DargUncommitted or LeavingKind.DargUnpushed => "Its branch has no remote yet: Sync now in the footer sets one up.",
        LeavingKind.Behind => "Pull and merge, then push again.",
        LeavingKind.SignIn => "Sign in to the remote (gh auth login for GitHub), then push again.",
        LeavingKind.Offline => "Push again once the network is back.",
        LeavingKind.PushRejected => "Look at why the remote refused it, then push it yourself.",
        _ => "",
    };
}
