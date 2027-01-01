using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class FlowRun : ObservableObject
{
    readonly Flow _flow;
    readonly string _task;
    readonly Func<FlowRun, int, string, AgentViewModel> _start;
    readonly AgentViewModel?[] _agents;
    readonly string?[] _reports;
    AgentViewModel? _waiting;
    int _stage;
    int _round;
    readonly Func<string>? _checkerNotes;
    readonly Action<Action>? _post;

    public string Name => _flow.Name;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Running))] public partial string Status { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Running))] public partial bool Ended { get; set; }
    public bool Running => !Ended;
    [ObservableProperty] public partial bool Finishing { get; set; }
    public event Action<AgentViewModel?, string, bool>? Finished;
    public string? Inconclusive { get; private set; }

    public FlowRun(Flow flow, string task, Func<FlowRun, int, string, AgentViewModel> start, Func<string>? checkerNotes = null, Action<Action>? post = null)
    {
        _flow = flow; _task = task; _start = start; _checkerNotes = checkerNotes; _post = post;
        _agents = new AgentViewModel?[flow.Stages.Count];
        _reports = new string?[flow.Stages.Count];
    }

    public void Begin() => Run(0);

    string Where => $"{_flow.Stages[_stage].Role} · stage {_stage + 1} of {_flow.Stages.Count}" + (_round > 0 ? $" · round {_round + 1}" : "");

    void Run(int stage)
    {
        _stage = stage;
        var s = _flow.Stages[stage];
        if (_agents[stage] is { } again)
        {
            Status = $"{_flow.Name}: {Where}";
            var from = _flow.Stages[stage - 1].Role;
            var report = _reports[stage - 1] ?? "";
            var msg = s.Checks ? FlowStore.RecheckPrompt(from, report)
                : $"The {from} has made changes after a send-back. Carry on with your brief in the light of them, and end with your hand-off as before.\n\n## The {from}'s report\n{report.Trim()}";
            Wait(again);
            again.Say($"From the {from} (round {_round + 1})", msg);
            return;
        }
        var handoffs = Enumerable.Range(0, stage).Where(i => _reports[i] is not null)
            .Select(i => (_flow.Stages[i].Role, _reports[i]!)).ToList();
        if (s.Checks && _checkerNotes is not null && _post is not null)
        {
            Status = $"{_flow.Name}: {Where} (reading the card's diff)";
            var read = _checkerNotes;
            Task.Run(() => { try { return read(); } catch { return ""; } })
                .ContinueWith(t => _post(() => { if (!Ended && _stage == stage && _agents[stage] is null) StartStage(stage, handoffs, t.Result); }), TaskScheduler.Default);
            return;
        }
        StartStage(stage, handoffs, null);
    }

    void StartStage(int stage, IReadOnlyList<(string Role, string Report)> handoffs, string? weakening)
    {
        var a = _start(this, stage, FlowStore.StagePrompt(_flow, stage, _task, handoffs, weakening));
        _agents[stage] = a;
        a.TurnEnded += error => OnTurn(a, error);
        Wait(a);
        Status = $"{_flow.Name}: {Where}";
    }

    void Wait(AgentViewModel a)
    {
        _waiting = a;
        _noted.Remove(a);
    }

    readonly HashSet<AgentViewModel> _noted = [];
    readonly HashSet<(int Stage, int Round)> _evidenceAsked = [];

    void OnTurn(AgentViewModel a, bool error)
    {
        if (Ended || a != _waiting) return;
        var s = _flow.Stages[_stage];
        var report = error ? "" : a.LastReply();
        if (!error && a.InBackground && !FlowStore.AsksToStop(report) && !(s.Checks && FlowStore.VerdictOf(report) != Verdict.None))
        {
            if (!_noted.Contains(a))
            {
                _noted.Add(a);
                a.AddNote($"The flow waits for the {s.Role}'s background task ({string.Join(", ", a.Background)}) to end before handing on");
            }
            return;
        }
        _waiting = null;
        if (error) { End(a, $"stopped: the {s.Role} ended with an error", false); return; }
        _reports[_stage] = report;
        if (FlowStore.AsksToStop(report)) { End(a, $"the {s.Role} said it can't succeed (FLOW: STOP)", false); return; }
        if (s.Checks)
        {
            var verdict = FlowStore.VerdictOf(report);
            if (verdict == Verdict.Pass && !FlowStore.HasEvidence(report))
            {
                if (!_evidenceAsked.Add((_stage, _round)))
                {
                    End(a, $"stopped: the {s.Role}'s PASS had no Evidence section, even when asked", false);
                    return;
                }
                a.AddNote($"The {s.Role}'s PASS has no Evidence section: asking for it");
                Wait(a);
                a.Say($"From the flow ({_flow.Name})", FlowStore.EvidenceAsk);
                return;
            }
            switch (verdict)
            {
                case Verdict.None:
                    End(a, $"stopped: the {s.Role} gave no VERDICT line", false);
                    return;
                case Verdict.Inconclusive:
                    Inconclusive = report;
                    End(a, $"the {s.Role} couldn't check it (INCONCLUSIVE): it waits for you", false);
                    return;
                case Verdict.Fail when _round >= _flow.MaxRounds:
                    End(a, $"{s.Role} still says FAIL after {_flow.MaxRounds} round(s) of fixes", false);
                    return;
                case Verdict.Fail:
                    _round++;
                    var back = FlowStore.IndexOf(_flow, s.SendsBackTo!);
                    a.AddNote($"Sent back to the {_flow.Stages[back].Role} (round {_round} of {_flow.MaxRounds})");
                    _stage = back;
                    Status = $"{_flow.Name}: {Where}";
                    var fixer = _agents[back]!;
                    Wait(fixer);
                    fixer.Say($"Sent back by the {s.Role} (round {_round} of {_flow.MaxRounds})",
                        FlowStore.SendBackPrompt(s.Role, report, _round, _flow.MaxRounds));
                    return;
            }
        }
        if (_stage + 1 < _flow.Stages.Count)
        {
            a.AddNote($"Handed on to the {_flow.Stages[_stage + 1].Role}");
            Run(_stage + 1);
        }
        else End(a, s.Checks ? $"{s.Role} says PASS" + (_round > 0 ? $" after {_round} round(s) of fixes" : "") : "done", true);
    }

    void End(AgentViewModel? a, string how, bool ok)
    {
        Ended = true;
        _waiting = null;
        Status = $"{_flow.Name}: {how}";
        a?.AddNote($"Flow {(ok ? "finished" : "ended")}: {how}", !ok);
        Finished?.Invoke(a, how, ok);
    }

    [RelayCommand]
    void StopFlow()
    {
        if (Ended) return;
        End(_waiting, "stopped by you", false);
    }
}
