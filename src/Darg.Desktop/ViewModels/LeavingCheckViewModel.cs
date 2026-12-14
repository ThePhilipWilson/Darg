using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The Leaving check panel (LEA-0005, docs/design/leaving-check.md): every project's findings as sentences, the
/// project on screen first, each with what can be done about it; ⇡ Push runs the push step on what the commit rules let
/// Darg push and says what went (the pushed-just-now note); Check again reads it all again. Opening it only reads: nothing
/// is pushed until Push is pressed. The check itself is <see cref="MainViewModel.RunLeaving"/>, as the API's.</summary>
public partial class LeavingCheckViewModel : ObservableObject
{
    readonly MainViewModel _main;

    public LeavingCheckViewModel(MainViewModel main, TimeProvider? clock = null)
    {
        _main = main;
        _clock = clock ?? TimeProvider.System;
    }
    readonly TimeProvider _clock;

    /// <summary>A box per project with something left, in the check's order.</summary>
    public ObservableCollection<LeavingProjectGroup> Groups { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title)), NotifyCanExecuteChangedFor(nameof(CheckAgainCommand), nameof(PushCommand))]
    public partial bool Busy { get; set; }

    /// <summary>What it is doing, or what the last run found, in a line.</summary>
    [ObservableProperty] public partial string Status { get; set; } = "";

    /// <summary>What the last push sent, and when ("Pushed just now (10:42): Site main → origin/main, 1 commit."); empty before one.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPushed))] public partial string PushedNote { get; set; } = "";
    public bool HasPushed => PushedNote.Length > 0;

    /// <summary>A push that pushed nothing and failed, in a line (its findings say which).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPushProblem))] public partial string PushProblem { get; set; } = "";
    public bool HasPushProblem => PushProblem.Length > 0;

    /// <summary>The last run found nothing left anywhere.</summary>
    [ObservableProperty] public partial bool Clean { get; set; }

    /// <summary>How many findings a push may fix.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PushLabel)), NotifyCanExecuteChangedFor(nameof(PushCommand))]
    public partial int Fixable { get; set; }

    /// <summary>Projects with nothing left, named in a line under the boxes.</summary>
    [ObservableProperty] public partial string CleanProjects { get; set; } = "";

    public string Title => Busy ? "Leaving check · checking…" : "Leaving check";
    public string PushLabel => Fixable > 0 ? $"⇡ Push what Darg may ({Fixable})" : "⇡ Push what Darg may";

    /// <summary>Reads every project again, pushing nothing.</summary>
    [RelayCommand(CanExecute = nameof(Idle))]
    public Task CheckAgain() => Run(push: false);

    /// <summary>The push step on every project: only repos whose commit rule is push, never forced.</summary>
    [RelayCommand(CanExecute = nameof(CanPush))]
    public Task Push() => Run(push: true);

    [RelayCommand] void Close() => _main.CloseLeaving();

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
            Show(runs);
            if (push) NotePushed(runs);
        }
        catch (Exception e)
        {
            Status = $"The check failed: {e.Message}";
        }
        finally { Busy = false; }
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

/// <summary>One project's box in the panel: its name and its findings.</summary>
public sealed class LeavingProjectGroup(string name, List<LeavingRowViewModel> rows)
{
    public string Name { get; } = name;
    public List<LeavingRowViewModel> Rows { get; } = rows;
    public string Heading => $"{Name} · {LeavingCheckViewModel.Count(Rows.Count, "thing")} left";
}

/// <summary>One finding: a line saying what it is (its kind, repo and branch, or the agent), the check's sentence, what can
/// be done about it, and a button to go there (the repo's code, or the agent).</summary>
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
    /// <summary>What the row is about, as a stranger would tell rows apart: "Commits not pushed · Site · main".</summary>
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

    /// <summary>What can be done about it, in a line.</summary>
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
