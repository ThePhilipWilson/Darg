using System.Globalization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class DesignViewModel : ObservableObject
{
    readonly ProjectConfig _config;
    readonly IFileStore _files;
    internal IFileStore Files => _files;
    int _generation;
    bool _pending, _again;
    public Action? AfterRead { get; set; }

    public string Folder { get; }
    public ObservableCollection<PlanNode> Tree { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPage))] public partial PlanNode? SelectedNode { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPage), nameof(ShowChat), nameof(NoPlanner))] public partial PlanPage? Page { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPlans), nameof(Empty))] public partial bool Loaded { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    public bool HasPage => Page is not null;
    public bool HasPlans => Tree.Count > 0;
    public bool Empty => Loaded && Tree.Count == 0 && !IsDrafting;
    public string EmptyText =>
        $"No plans yet. A plan is a markdown file in {Folder}: goals, what it isn't doing, the questions only you can answer, " +
        "the design, and the cards it makes. Each one opens here in its parts.";

    public Func<string, AgentViewModel?>? AgentFor { get; set; }
    public Func<string, bool>? OpenCard { get; set; }
    public Action<string>? OpenBoard { get; set; }
    public Func<string, string, string?>? SendBack { get; set; }
    public Action<string>? OpenReport { get; set; }
    public Action? BoardsChanged { get; set; }
    public CardMaking CardMaking { get; set; }
    public string? ReportsFolder { get; set; }

    readonly IShellOpen _shell;

    readonly IUiThread _ui;

    readonly IEnvironment? _environment;
    readonly TimeProvider _clock;

    public DesignViewModel(ProjectConfig config, string folder, IShellOpen shell, IFileStore files, IUiThread? ui = null, IEnvironment? environment = null, TimeProvider? clock = null)
    {

        _ui = ui ?? UiThreads.Real;

        _shell = shell;

        _environment = environment;

        _clock = clock ?? TimeProvider.System;
        _config = config;
        _files = files;
        CardMaking = new CardMaking(files);
        Folder = folder;
    }


    public const string WholePlan = "Whole plan";
    public IReadOnlyList<string> Kinds { get; } = ["Feature", "Project"];
    [ObservableProperty] public partial string Kind { get; set; } = "Feature";
    [ObservableProperty] public partial string Idea { get; set; } = "";
    public Func<string, PlanKind, AgentViewModel>? StartPlanner { get; set; }
    public bool CanPlan => StartPlanner is not null;
    public Func<string, AgentViewModel?>? PlannerFor { get; set; }
    public Func<string, string, AgentViewModel?>? StartReviser { get; set; }
    public Func<string, string, AgentViewModel?>? AdoptPlanner { get; set; }
    public Func<string, string, (AgentViewModel Agent, string File)>? StartFeaturePlanner { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowChat), nameof(HasPlanner), nameof(NoPlanner), nameof(PlannerText), nameof(PlannerWaiting))] public partial AgentViewModel? Planner { get; set; }
    public string PlannerText => Planner is { } a ? "planner: " + PlannerState(a, IsDrafting) : "";
    public bool PlannerWaiting => Planner is { NeedsYou: true };

    internal static string PlannerState(AgentViewModel a, bool drafting) => a.State switch
    {
        AgentState.NeedsYou => "waiting on you",
        AgentState.Starting or AgentState.Working => drafting ? "drafting" : a.StateText,
        AgentState.Exited => "stopped",
        _ when a.TurnFailed => "stopped with an error",
        _ when a.StateText.StartsWith("out of usage", StringComparison.Ordinal) => a.StateText,
        _ => "idle",
    };

    internal static string? PlannerAsk(AgentViewModel? a)
    {
        if (a is not { NeedsYou: true }) return null;
        if (a.Items.OfType<QuestionItem>().LastOrDefault(q => q.Pending) is { } q)
            return "The planner asks: " + (q.Questions.FirstOrDefault()?.Question is { Length: > 0 } text ? text : "a question");
        if (a.Items.OfType<PermissionItem>().LastOrDefault(p => p.Pending) is { } p) return $"The planner asks to use {p.Tool}";
        return "The planner waits on you";
    }

    AgentViewModel? _watchedPlanner;
    partial void OnPlannerChanged(AgentViewModel? value)
    {
        if (_watchedPlanner is not null) _watchedPlanner.PropertyChanged -= PlannerPropertyChanged;
        _watchedPlanner = value;
        if (value is null) return;
        value.PropertyChanged += PlannerPropertyChanged;
        if (_planners.TryAdd(value, value.NeedsYou)) value.PropertyChanged += WatchedPlannerChanged;
    }

    void PlannerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AgentViewModel.State) or nameof(AgentViewModel.Steps) or nameof(AgentViewModel.TurnFailed))) return;
        OnPropertyChanged(nameof(PlannerText));
        OnPropertyChanged(nameof(PlannerWaiting));
    }

    readonly Dictionary<AgentViewModel, bool> _planners = [];

    void WatchPlanners(IEnumerable<PlanDoc> plans)
    {
        var now = plans.Select(p => PlannerFor?.Invoke(p.File)).Append(Planner).OfType<AgentViewModel>().Distinct().ToList();
        foreach (var old in _planners.Keys.Except(now).ToList()) { old.PropertyChanged -= WatchedPlannerChanged; _planners.Remove(old); }
        foreach (var a in now)
        {
            if (!_planners.ContainsKey(a)) a.PropertyChanged += WatchedPlannerChanged;
            _planners[a] = a.NeedsYou;
        }
    }

    void WatchedPlannerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AgentViewModel.State) || sender is not AgentViewModel a || !_planners.TryGetValue(a, out var was)) return;
        if (was == a.NeedsYou) return;
        _planners[a] = a.NeedsYou;
        _ui.Post(Reload);
    }
    public bool HasPlanner => Planner is not null;
    public bool ShowChat => CanPlan && (Planner is not null || Page is not null);
    public bool NoPlanner => Planner is null && Page is not null;
    [ObservableProperty] public partial string Ask { get; set; } = "";
    public ObservableCollection<string> ChangeParts { get; } = [WholePlan];
    [ObservableProperty] public partial string? ChangePart { get; set; } = WholePlan;
    partial void OnChangePartChanged(string? value) { if (value is null) ChangePart = WholePlan; }

    (AgentViewModel Agent, string File)? _draft;
    string? _selectAfter;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Empty), nameof(DraftingText), nameof(PlannerText))] public partial bool IsDrafting { get; private set; }
    public string DraftingText => _draft is { } d
        ? $"The planner is drafting {Path.GetFileName(d.File)} from your line. It opens here when its turn ends; its chat is on the right." : "";

    [RelayCommand]
    void StartPlan()
    {
        var idea = Idea.Trim();
        if (idea.Length == 0) { Status = "Say in a line what to plan: a feature, or a whole project."; return; }
        if (StartPlanner is null) { Status = "Planning needs the project's agents."; return; }
        try { StartPlanner(idea, Kind == "Project" ? PlanKind.Project : PlanKind.Feature); Idea = ""; }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Status = e.Message; }
    }

    internal void Drafting(AgentViewModel agent, string file)
    {
        _draft = (agent, file);
        _selecting = true; SelectedNode = null; _selecting = false;
        Page = null;
        Planner = agent;
        IsDrafting = true;
        Status = $"Drafting {Path.GetFileName(file)}: it opens here when the planner's turn ends.";
        AfterTurn(agent, () =>
        {
            if (!_files.Exists(file)) { Status = $"The planner's turn ended without writing {Path.GetFileName(file)}: ask it why in the chat."; return; }
            NotePlanner(agent);
            if (IsDrafting && _draft?.File == file) { _selectAfter = file; IsDrafting = false; }
            Status = $"{Path.GetFileName(file)} drafted: a draft to judge. Answer its questions, edit a part, or ask the planner beside it.";
            Reload();
        });
    }

    [RelayCommand]
    void AskPlanner()
    {
        var text = Ask.Trim();
        if (text.Length == 0) return;
        var file = Page?.File ?? (IsDrafting ? _draft?.File : null);
        if (file is null) return;
        if (Planner is { Working: true }) { Status = "The planner is at work: wait for its turn to end."; return; }
        var part = ChangePart is { } p && p != WholePlan ? p : null;
        PlanHold? hold = null;
        if (part is not null)
            try { hold = PlanHold.Start(file, part, _files); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var sent = Core.Planning.Planner.ChangeMessage(file, part, text);
        var agent = Planner;
        if (agent is null)
        {
            agent = StartReviser?.Invoke(file, sent);
            if (agent is null) { hold?.Dispose(); return; }
            Planner = agent;
        }
        else agent.Say(text, sent);
        Ask = "";
        Status = part is null ? "Sent to the planner." : $"Asked the planner to change {part}: anything else it changes is put back.";
        AfterTurn(agent, () =>
        {
            if (hold is not null)
            {
                try
                {
                    var put = hold.Finish();
                    var kept = hold.Kept.Where(k => !put.Contains(k)).ToList();
                    Status = (put.Count > 0
                        ? $"The planner changed {part}, and {string.Join(", ", put)} too: put back, so only {part} changed (the put-back isn't committed)."
                        : $"The planner changed {part}.")
                        + (kept.Count > 0
                            ? $" It also changed {string.Join(", ", kept)} right where you wrote there meanwhile, so that change stayed with yours: check it."
                            : "");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Couldn't check what the planner changed: {e.Message}"; }
            }
            if (Page is null && IsDrafting && _files.Exists(file)) { _selectAfter = file; IsDrafting = false; }
            NotePlanner(agent);
            Reload();
        });
    }

    void AfterTurn(AgentViewModel agent, Action then)
    {
        void Ended(bool _) { agent.TurnEnded -= Ended; _ui.Post(then); }
        agent.TurnEnded += Ended;
    }

    partial void OnPageChanged(PlanPage? value)
    {
        List<string> parts = value is null ? [] : ["Goals", value.NotDoing.Name, "Questions", "Design", value.Plan.IsProject ? "Features" : "Cards"];
        if (!ChangeParts.Skip(1).SequenceEqual(parts))
        {
            var keep = ChangePart;
            while (ChangeParts.Count > 1) ChangeParts.RemoveAt(1);
            foreach (var p in parts) ChangeParts.Add(p);
            ChangePart = keep is not null && ChangeParts.Contains(keep) ? keep : WholePlan;
        }
        if (value is not null)
        {
            var listed = PlannerFor?.Invoke(value.File);
            Planner = listed ?? (value.Plan.PlannerSession is { Length: > 0 } session ? AdoptPlanner?.Invoke(value.File, session) : null);
            if (listed is { Working: false } && listed.SessionId is { } sid && sid != value.Plan.PlannerSession) NotePlanner(listed);
        }
        else if (!IsDrafting) Planner = null;
    }

    void NotePlanner(AgentViewModel agent)
    {
        if (agent.Plan is not { } file || agent.SessionId is not { Length: > 0 } session || !_files.Exists(file)) return;
        try
        {
            if (!PlanStore.SetProperty(file, PlanStore.PlannerKey, session, _files)) return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        Commit(file, "its planner chat", quiet: true);
    }

    CommitRule? RuleFor(string file) => Commits.For(_config, Path.GetDirectoryName(file));

    public Task<PlanCommits.Result> LastCommit { get; private set; } = Task.FromResult(new PlanCommits.Result(PlanCommits.Outcome.Nothing));

    void Commit(string file, string what, bool quiet = false)
    {
        var said = Status;
        var commit = LastCommit = PlanCommits.Queue(file, what, RuleFor(file), GitRunner.Default.Git);
        commit.ContinueWith(t => _ui.Post(() =>
        {
            var text = t.Result.Text;
            if (text.Length == 0 || Status != said) return;
            if (quiet && t.Result.Outcome is PlanCommits.Outcome.Committed or PlanCommits.Outcome.Pushed) return;
            Status = said.Length == 0 ? text : $"{said} {text}";
        }), TaskScheduler.Default);
    }

    public void Reload()
    {
        if (_pending) { _again = true; return; }
        _pending = true;
        var gen = ++_generation;
        var boards = _config.Boards;
        var reports = ReportsFolder;
        _ = Task.Run(() =>
        {
            List<PlanDoc> plans; List<BoardCard> cards; List<AgentReport> log;
            try
            {
                plans = PlanStore.List(Folder, _files);
                cards = CardIndex.Read(_files, boards);
                log = reports is null ? [] : ReportStore.List(reports, _files);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { plans = []; cards = []; log = []; }
            AfterRead?.Invoke();
            _ui.Post(() =>
            {
                _pending = false;
                if (gen == _generation) Apply(plans, cards, log);
                if (_again) { _again = false; Reload(); }
            });
        });
    }

    List<PlanDoc> _plans = [];

    void Apply(List<PlanDoc> plans, List<BoardCard> cards, List<AgentReport> log)
    {
        _plans = plans;
        var keep = _selectAfter ?? SelectedNode?.Plan.File;
        _selectAfter = null;
        var expanded = Flatten(Tree).Where(n => !n.IsExpanded).Select(n => n.Plan.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index = Blockers.Index(cards);
        PlanNode Node(PlanStore.Node n) =>
            new(n.Plan, Progress(n, index), n.Children.Select(Node), NeedsCount(n, index)) { IsExpanded = !expanded.Contains(n.Plan.File) };
        WatchPlanners(plans);
        var roots = PlanStore.Tree(plans).Select(Node).ToList();
        Tree.Clear();
        foreach (var r in roots) Tree.Add(r);
        OnPropertyChanged(nameof(HasPlans));
        OnPropertyChanged(nameof(Empty));
        Loaded = true;
        if (IsDrafting) return;
        var pick = Flatten(Tree).FirstOrDefault(n => string.Equals(n.Plan.File, keep, StringComparison.OrdinalIgnoreCase)) ?? Tree.FirstOrDefault();
        if (Page is { Editing: true } open && pick is not null && string.Equals(open.File, pick.Plan.File, StringComparison.OrdinalIgnoreCase))
        {
            open.RefreshCards(pick.Plan, index, pick.SubPlans, plans);
            _selecting = true; SelectedNode = pick; _selecting = false;
            return;
        }
        _selecting = true; SelectedNode = pick; _selecting = false;
        Page = pick is null ? null : new PlanPage(this, pick.Plan, index, log, plans, pick.SubPlans);
    }

    bool _selecting;
    partial void OnSelectedNodeChanged(PlanNode? value)
    {
        if (_selecting) return;
        if (value is not null) IsDrafting = false;
        Page = value is null ? null : new PlanPage(this, value.Plan, Blockers.Index(CardIndex.Read(_files, _config.Boards)),
            ReportsFolder is null ? [] : ReportStore.List(ReportsFolder, _files), _plans, value.SubPlans);
    }

    static IEnumerable<PlanNode> Flatten(IEnumerable<PlanNode> nodes) => nodes.SelectMany(n => Flatten(n.Children).Prepend(n));

    internal static (int Done, int Total) Count(PlanDoc plan, IReadOnlyDictionary<string, BoardCard> index) =>
        (plan.Cards.Count(c => c.Made && index.TryGetValue(c.Id, out var b) && b.Done), plan.Cards.Count);

    static string Progress(PlanStore.Node node, IReadOnlyDictionary<string, BoardCard> index)
    {
        int done = 0, total = 0;
        void Add(PlanStore.Node n)
        {
            var (d, t) = Count(n.Plan, index);
            done += d; total += t;
            foreach (var c in n.Children) Add(c);
        }
        Add(node);
        return total == 0 ? "" : $"{done}/{total}";
    }

    int NeedsCount(PlanStore.Node node, IReadOnlyDictionary<string, BoardCard> index) =>
        PlanNeeds.Of(node.Plan, index, _files).Count + (PlannerAsk(PlannerFor?.Invoke(node.Plan.File)) is null ? 0 : 1)
        + node.Children.Sum(c => NeedsCount(c, index));

    internal List<PlanNeedRow> NeedsOf(PlanDoc plan, IReadOnlyList<PlanDoc> sub, IReadOnlyDictionary<string, BoardCard> index)
    {
        var rows = new List<PlanNeedRow>();
        foreach (var p in sub.Prepend(plan))
        {
            var from = p == plan ? "" : (p.Title.Length > 0 ? p.Title : p.Slug);
            if (PlannerAsk(PlannerFor?.Invoke(p.File)) is { } ask)
                rows.Add(new PlanNeedRow(this, new PlanNeed(PlanNeedKind.Question, p.File, ask), from, planner: true));
            rows.AddRange(PlanNeeds.Of(p, index, _files).Select(n => new PlanNeedRow(this, n, from)));
        }
        return rows;
    }

    public event Action<PlanQuestionRow>? QuestionShown;
    public event Action? ChatShown;

    internal void OpenNeed(PlanNeedRow row)
    {
        var need = row.Need;
        if (need.Card is { } card && need.Kind is PlanNeedKind.Decision or PlanNeedKind.Qa) { ShowCard(card); return; }
        if (Page is null || !string.Equals(Page.File, need.PlanFile, StringComparison.OrdinalIgnoreCase))
        {
            var node = Flatten(Tree).FirstOrDefault(n => string.Equals(n.Plan.File, need.PlanFile, StringComparison.OrdinalIgnoreCase));
            if (node is null) { Status = $"{Path.GetFileName(need.PlanFile)} isn't in the plans any more."; return; }
            SelectedNode = node;
        }
        if (row.Planner) { ChatShown?.Invoke(); return; }
        if (Page?.Questions.FirstOrDefault(q => q.Question == need.Question) is not { } question)
        { Status = $"No question \"{need.Question}\" in {Path.GetFileName(need.PlanFile)} any more."; return; }
        foreach (var q in Page.Questions) q.Highlighted = q == question;
        QuestionShown?.Invoke(question);
    }

    internal void Answer(PlanQuestionRow q, string answer, string? what = null)
    {
        if (string.IsNullOrWhiteSpace(answer) || Page is not { } page) return;
        try
        {
            if (!PlanStore.Answer(page.File, q.Question, answer, _environment?.UserName ?? "", _clock.GetLocalNow().DateTime, _files))
            { Status = $"No question \"{q.Question}\" in {Path.GetFileName(page.File)} any more: it changed on disk."; Reload(); return; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Couldn't write the answer: {e.Message}"; return; }
        Status = $"Answered \"{q.Question}\": {answer.Trim()}. Saved to {Path.GetFileName(page.File)}.";
        var changed = q.ByAgent && !answer.Trim().Equals(q.Chosen, StringComparison.OrdinalIgnoreCase);
        if (changed && q.DecidedCard is { } card)
        {
            var failed = SendBack?.Invoke(card, $"I changed a choice made on this card. In {Path.GetFileName(page.File)}, the question \"{q.Question}\" " +
                $"was answered \"{q.Chosen}\" by its agent; the answer is now \"{answer.Trim()}\". Change the work to match, and leave the plan's answer as it is.");
            Status += failed is null ? $" {card} sent back with the new answer." : $" {card} not sent back: {failed}";
        }
        Commit(page.File, what ?? (changed ? $"changed the agent's answer to \"{q.Question}\": {answer.Trim()}" : $"answered \"{q.Question}\": {answer.Trim()}"));
        Reload();
    }

    internal void Keep(PlanQuestionRow q) => Answer(q, q.Chosen, $"kept the agent's answer to \"{q.Question}\": {q.Chosen}");

    internal bool Save(PlanTextPart part, string text)
    {
        if (Page is not { } page) return false;
        try { PlanStore.SetSection(page.File, part.Name, text, _files); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Couldn't save {part.Name}: {e.Message}"; return false; }
        Status = $"{part.Name} saved to {Path.GetFileName(page.File)}.";
        Commit(page.File, $"edited {part.Label}");
        Reload();
        return true;
    }

    readonly Dictionary<string, HashSet<string>> _wroteUnticked = new(StringComparer.OrdinalIgnoreCase);

    internal HashSet<string> UntickedFor(string file, bool features, IReadOnlyList<string> inFile)
    {
        var key = features ? file + "#features" : file;
        var read = new HashSet<string>(inFile, StringComparer.OrdinalIgnoreCase);
        if (!_wroteUnticked.TryGetValue(key, out var wrote)) return read;
        if (!wrote.SetEquals(read)) return new(wrote, StringComparer.OrdinalIgnoreCase);
        _wroteUnticked.Remove(key);
        return read;
    }

    internal void SetUnticked(string file, bool features, IReadOnlyCollection<string> titles)
    {
        _wroteUnticked[features ? file + "#features" : file] = new(titles, StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!PlanStore.SetList(file, features ? PlanStore.UntickedFeaturesKey : PlanStore.UntickedKey, titles, _files)) return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"Couldn't keep the ticks in {Path.GetFileName(file)}: {e.Message}"; return; }
        var rows = features ? "features" : "cards";
        Commit(file, titles.Count == 0 ? $"every {(features ? "feature" : "card")} ticked" : $"unticked {rows}: {string.Join(", ", titles)}", quiet: true);
    }

    public Task<PlanStore.MadeCards> Make(string file, IEnumerable<string>? only, bool confirmOpen, bool skipBlocked = false) =>
        Making([file], boards => CardMaking.PlanCards(file, boards, _files, only, confirmOpen, skipBlocked));

    public Task<PlanStore.MadeCards> MakeAll(string file, bool confirmOpen, bool skipBlocked = false)
    {
        IReadOnlyList<string> files;
        try
        {
            var plans = PlanStore.List(Folder, _files);
            var project = plans.FirstOrDefault(p => PlanScope.SameFile(p, PlanDoc.Load(file, _files)));
            files = project is null ? [file] : PlanStore.FeaturePlans(project, plans).Prepend(project).Select(p => p.File).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { files = [file]; }
        return Making(files, boards => CardMaking.PlanAll(file, boards, _files, confirmOpen, skipBlocked));
    }

    async Task<PlanStore.MadeCards> Making(IReadOnlyList<string> files, Func<string, Task<PlanStore.MadeCards>> make)
    {
        PlanStore.MadeCards result;
        try
        {
            if (_config.Boards is not { Length: > 0 } boards) throw new InvalidOperationException($"{_config.Name} has no boards folder.");
            result = await make(boards);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Status = $"Couldn't make the cards: {e.Message}";
            foreach (var f in files) Commit(f, "made some cards before it failed");
            Reload();
            BoardsChanged?.Invoke();
            return new PlanStore.MadeCards("", [], e.Message, false, [], false);
        }
        if (result.NeedsConfirm && result.Problem.Length == 0)
        {
            Status = $"{result.OpenQuestions.Count} {(result.OpenQuestions.Count == 1 ? "question is" : "questions are")} still open. Press again to make the cards anyway.";
            return result;
        }
        if (result.Problem.Length > 0) { Status = result.Problem; return result; }
        var boardsMade = result.Detail.Select(m => m.Board).Distinct().ToList();
        Status = $"Made {result.Made.Count} {(result.Made.Count == 1 ? "card" : "cards")} on {string.Join(", ", boardsMade)}" +
                 (result.CreatedBoards.Count > 0 ? $" ({(result.CreatedBoards.Count == 1 ? "a new board" : $"{result.CreatedBoards.Count} new boards")})" : "") + ": " +
                 string.Join(", ", result.Made.Select(m => m.Id)) + (boardsMade.Count > 1 ? ". The ids are in the plans." : $". The ids are in {Path.GetFileName(result.Detail[0].PlanFile)}.") +
                 (result.Cant.Count > 0 ? $" {result.Cant.Count} left unmade: the marked rows say why." : "");
        foreach (var g in result.Detail.GroupBy(m => m.PlanFile, StringComparer.OrdinalIgnoreCase))
            Commit(g.Key, "made " + string.Join(", ", g.Select(m => m.Id)));
        BoardsChanged?.Invoke();
        Reload();
        return result;
    }

    internal bool IsDraftingPlan(string slug)
    {
        var path = Path.Combine(Folder, slug + ".md");
        return !_files.Exists(path) && PlannerFor?.Invoke(path) is { IsLiveOnCard: true };
    }

    public sealed record MadeFeatures(IReadOnlyList<(string Title, string File, string Agent)> Started, string Problem, bool NeedsConfirm, IReadOnlyList<string> OpenQuestions);

    public MadeFeatures MakeFeatures(string file, IEnumerable<string>? only, bool confirmOpen)
    {
        MadeFeatures Stop(string problem, IReadOnlyList<string>? open = null) { Status = problem; return new([], problem, false, open ?? []); }
        if (StartFeaturePlanner is null) return Stop("Planning needs the project's agents.");
        PlanDoc plan; List<PlanDoc> plans;
        try { plan = PlanDoc.Load(file, _files); plans = PlanStore.List(Folder, _files); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Stop($"Couldn't read {Path.GetFileName(file)}: {e.Message}"); }
        if (!plan.IsProject) return Stop($"{Path.GetFileName(file)} is a feature plan: only a project plan has features to plan.");
        if (plan.Status == "dropped") return Stop("The plan is dropped.");
        var open = plan.OpenQuestions.Select(q => q.Question).ToList();
        var todo = PlanStore.FeaturesToPlan(plan, plans, IsDraftingPlan);
        var pick = only?.Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        if (pick is not null)
            foreach (var o in pick.Where(o => !todo.Any(f => f.Title.Equals(o, StringComparison.OrdinalIgnoreCase))))
                return Stop($"No feature \"{o}\" in the plan without a plan of its own.", open);
        var rows = todo.Where(f => pick is null || pick.Any(o => o.Equals(f.Title, StringComparison.OrdinalIgnoreCase))).ToList();
        if (rows.Count == 0) return Stop("Every feature in the plan has a plan of its own already.", open);
        if (open.Count > 0 && !confirmOpen)
        {
            Status = $"{open.Count} {(open.Count == 1 ? "question is" : "questions are")} still open. Press again to draft the feature plans anyway.";
            return new([], "", true, open);
        }
        var started = new List<(string, string, string)>();
        var problem = "";
        foreach (var f in rows)
        {
            try
            {
                var (agent, planFile) = StartFeaturePlanner(f.Idea, plan.Slug);
                PlanStore.SetFeatureLink(file, f.Title, Path.GetFileName(planFile), _files);
                started.Add((f.Title, planFile, agent.Id));
                AfterTurn(agent, () => { NotePlanner(agent); Reload(); });
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            { problem = $"Couldn't start a planner on \"{f.Title}\": {e.Message}"; break; }
        }
        try { if (started.Count > 0 && plan.Status != "agreed") PlanStore.SetProperty(file, "status", "agreed", _files); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (problem.Length == 0) problem = $"Couldn't set the plan agreed: {e.Message}"; }
        Status = (started.Count == 0 ? "" : $"Drafting {started.Count} feature {(started.Count == 1 ? "plan" : "plans")}: " +
                 string.Join(", ", started.Select(s => Path.GetFileName(s.Item2))) + $". Each shows under {(plan.Title.Length > 0 ? plan.Title : plan.Slug)} when its planner's turn ends; " +
                 $"the links are in {Path.GetFileName(file)}. ") + problem;
        if (started.Count > 0) Commit(file, "drafting feature plans for " + string.Join(", ", started.Select(s => s.Item1)));
        Reload();
        return new(started, problem, false, open);
    }

    internal void ShowCard(string id)
    {
        if (OpenCard?.Invoke(id) != true) Status = $"No board of {_config.Name} has {id}.";
    }

    internal void ShowPlan(string link)
    {
        var name = Path.GetFileNameWithoutExtension(link.Split('#')[0]);
        var node = Flatten(Tree).FirstOrDefault(n => n.Plan.Slug.Equals(name, StringComparison.OrdinalIgnoreCase) || n.Plan.Title.Equals(link, StringComparison.OrdinalIgnoreCase));
        if (node is null) { Status = $"No plan {link} in {Folder}."; return; }
        SelectedNode = node;
    }

    internal void ShowFile(string file)
    {
        if (Flatten(Tree).FirstOrDefault(n => string.Equals(n.Plan.File, file, StringComparison.OrdinalIgnoreCase)) is { } node) SelectedNode = node;
    }

    internal void ShowBoard(string board) => OpenBoard?.Invoke(board);
    internal void ShowReport(string file) => OpenReport?.Invoke(file);

    [RelayCommand]
    void Refresh() => Reload();

    [RelayCommand]
    void OpenFile()
    {
        var target = Page?.File ?? Folder;
        if (Page is null && !_files.DirectoryExists(Folder)) return;
        if (!_shell.Open(target)) Status = $"Couldn't open {target}";
    }
}

public sealed partial class PlanNode : ObservableObject
{
    public PlanDoc Plan { get; }
    public string Title => Plan.Title.Length > 0 ? Plan.Title : Plan.Slug;
    public string Mark => Plan.Status is "agreed" ? "" : Plan.Status;
    public bool HasMark => Mark.Length > 0;
    public bool Dropped => Plan.Status == "dropped";
    public string Progress { get; }
    public string Tip => $"{Title}\n{(Plan.IsProject ? "Project" : "Feature")} plan · {Plan.Status}" + (Progress.Length > 0 ? $" · {Progress} cards done" + (Plan.IsProject ? ", with its features'" : "") : "") + $"\n{Plan.File}";
    public int Needs { get; }
    public bool HasNeeds => Needs > 0;
    public string NeedsText => $"● {Needs}";
    public string NeedsTip => $"{Needs} waiting on you" + (Children.Count > 0 ? ", with the plans under it" : "");
    public ObservableCollection<PlanNode> Children { get; }
    public IReadOnlyList<PlanDoc> SubPlans => Children.SelectMany(c => c.SubPlans.Prepend(c.Plan)).ToList();
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;

    public PlanNode(PlanDoc plan, string progress, IEnumerable<PlanNode> children, int needs = 0)
    {
        Plan = plan;
        Progress = progress;
        Children = new(children);
        Needs = needs;
    }
}

public sealed partial class PlanPage : ObservableObject
{
    readonly DesignViewModel _owner;
    public PlanDoc Plan { get; private set; }
    public string File => Plan.File;
    public string Title => Plan.Title.Length > 0 ? Plan.Title : Plan.Slug;
    public string Intro => Plan.Intro;
    public bool HasIntro => Intro.Length > 0;
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Built))] public partial string State { get; private set; } = "";
    public bool Built => State == "built";
    public ObservableCollection<PlanNeedRow> Needs { get; } = [];
    public bool HasNeeds => Needs.Count > 0;
    public string NeedsHeading => $"Needs you · {Needs.Count}";
    public bool HasBoard => Plan.Board.Length > 0;
    public string BoardText => $"▦ {Plan.Board}";
    public PlanTextPart Goals { get; }
    public PlanTextPart NotDoing { get; }
    public PlanTextPart Design { get; }
    public IReadOnlyList<PlanQuestionRow> Questions { get; }
    public bool HasQuestions => Questions.Count > 0;
    public string QuestionsHeading => Plan.OpenQuestions.Count is var n and > 0 ? $"Questions · {n} open" : "Questions";
    public ObservableCollection<PlanCardRow> Cards { get; } = [];
    public bool ShowCards => !Plan.IsProject || Plan.Cards.Count > 0;
    public bool HasCards => Cards.Count > 0;
    public IReadOnlyList<PlanFeatureRow> Features { get; }
    public bool ShowFeatures => Plan.IsProject;
    public bool HasFeatures => Features.Count > 0;


    internal HashSet<string> UntickedFeatures { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MakeFeaturesText), nameof(FeaturesOpenText))] public partial bool ConfirmingFeatures { get; set; }
    public int FeatureMakeCount => Features.Count(f => f.Proposed && f.Ticked);
    public bool CanMakeFeatures => FeatureMakeCount > 0;
    public bool HasProposedFeatures => Features.Any(f => f.Proposed);
    public string MakeFeaturesText => ConfirmingFeatures ? $"Draft {FeatureMakeCount} anyway"
        : $"Draft {FeatureMakeCount} feature {(FeatureMakeCount == 1 ? "plan" : "plans")}";
    public bool HasFeaturesOpenQuestions => Plan.OpenQuestions.Count > 0 && HasProposedFeatures;
    public string FeaturesOpenText => "Still open: " + string.Join("; ", OpenQuestionList) + (ConfirmingFeatures ? ". Press again to draft the feature plans anyway." : ".");

    internal void FeatureTickChanged(PlanFeatureRow row)
    {
        if (row.Ticked) UntickedFeatures.Remove(row.Title); else UntickedFeatures.Add(row.Title);
        _owner.SetUnticked(File, features: true, UntickedFeatures.Where(t => Features.Any(f => f.Proposed && f.Title.Equals(t, StringComparison.OrdinalIgnoreCase))).ToList());
        ConfirmingFeatures = false;
        NotifyFeatures();
    }

    void NotifyFeatures()
    {
        OnPropertyChanged(nameof(FeatureMakeCount)); OnPropertyChanged(nameof(CanMakeFeatures)); OnPropertyChanged(nameof(MakeFeaturesText));
        OnPropertyChanged(nameof(HasProposedFeatures)); OnPropertyChanged(nameof(HasFeaturesOpenQuestions)); OnPropertyChanged(nameof(FeaturesOpenText));
    }

    [RelayCommand]
    void MakeFeatures()
    {
        var only = Features.Where(f => f.Proposed && f.Ticked).Select(f => f.Title).ToList();
        if (only.Count == 0) return;
        var result = _owner.MakeFeatures(File, only, ConfirmingFeatures);
        ConfirmingFeatures = result.NeedsConfirm;
        NotifyFeatures();
    }
    public IReadOnlyList<PlanLogRow> Log { get; }
    public bool HasLog => Log.Count > 0;
    public bool Editing => Goals.Editing || NotDoing.Editing || Design.Editing;

    internal HashSet<string> Unticked { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MakeText))] public partial bool Confirming { get; set; }
    public int MakeCount => Cards.Count(c => c.Proposed && c.Ticked);
    PlanMaking.Check _check = new([], []);
    public int CantCount => _check.Cant.Count;
    public int CanCount => _check.Ordered.Count;
    public bool CanMake => CanCount > 0;
    public bool HasProposed => Cards.Any(c => c.Proposed);
    public bool HasCant => CantCount > 0 && HasProposed;
    public string CantText => CanCount == 0
        ? $"None of the {MakeCount} ticked can be made yet: each marked row says why."
        : $"{CantCount} of the {MakeCount} ticked can't be made yet: each marked row says why. The button makes the other {CanCount}.";
    public string MakeText => CantCount == 0
        ? (Confirming ? $"Make {MakeCount} anyway" : $"Make {MakeCount} {(MakeCount == 1 ? "card" : "cards")}")
        : CanCount == 0 ? "None can be made yet" : $"Make the {CanCount} that can be made" + (Confirming ? " anyway" : "");
    public IReadOnlyList<string> OpenQuestionList => Plan.OpenQuestions.Select(q => q.Question).ToList();
    public bool HasOpenQuestions => Plan.OpenQuestions.Count > 0 && HasProposed;
    public string OpenQuestionsText => "Still open: " + string.Join("; ", OpenQuestionList) + (Confirming ? ". Press again to make the cards anyway." : ".");

    internal void TickChanged(PlanCardRow row)
    {
        if (row.Ticked) Unticked.Remove(row.Title); else Unticked.Add(row.Title);
        _owner.SetUnticked(File, features: false, Unticked.Where(t => Cards.Any(c => c.Proposed && c.Title.Equals(t, StringComparison.OrdinalIgnoreCase))).ToList());
        Confirming = false;
        NotifyMake();
    }

    void Recheck()
    {
        var rows = Cards.Where(c => c.Proposed && c.Ticked)
            .Select(c => Plan.Cards.FirstOrDefault(p => !p.Made && p.Title == c.Title)).OfType<PlanCard>()
            .Select(c => new PlanMaking.Row(Plan, c)).ToList();
        _check = PlanMaking.Plan(Scope, rows);
        foreach (var c in Cards)
            c.CantMake = c.Proposed && c.Ticked && Plan.Cards.FirstOrDefault(p => !p.Made && p.Title == c.Title) is { } pc ? _check.ReasonFor(Plan, pc) ?? "" : "";
    }

    void NotifyMake()
    {
        Recheck();
        OnPropertyChanged(nameof(MakeCount)); OnPropertyChanged(nameof(CanMake)); OnPropertyChanged(nameof(MakeText));
        OnPropertyChanged(nameof(HasProposed)); OnPropertyChanged(nameof(HasOpenQuestions)); OnPropertyChanged(nameof(OpenQuestionsText));
        OnPropertyChanged(nameof(CantCount)); OnPropertyChanged(nameof(CanCount)); OnPropertyChanged(nameof(HasCant)); OnPropertyChanged(nameof(CantText));
    }

    [RelayCommand]
    async Task MakeCards()
    {
        var only = Cards.Where(c => c.Proposed && c.Ticked).Select(c => c.Title).ToList();
        if (only.Count == 0) return;
        var result = await _owner.Make(File, only, Confirming, skipBlocked: CantCount > 0);
        Confirming = result.NeedsConfirm;
        NotifyMake();
    }


    PlanMaking.Check _all = new([], []);
    int _allRows;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MakeAllText))] public partial bool ConfirmingAll { get; set; }
    public int FeaturePlanCount => Plan.IsProject ? PlanStore.FeaturePlans(Plan, _plans).Count : 0;
    public bool ShowMakeAll => Plan.IsProject && FeaturePlanCount > 0;
    public bool CanMakeAll => _all.Ordered.Count > 0;
    public string MakeAllText => _allRows == 0 ? "Every card made"
        : (_all.Cant.Count == 0 ? $"Make all {_allRows} cards" : _all.Ordered.Count == 0 ? "None can be made yet" : $"Make the {_all.Ordered.Count} of {_allRows} that can be made")
          + (ConfirmingAll && _all.Ordered.Count > 0 ? " anyway" : "");
    public string MakeAllHint => _allRows == 0 ? "Every ticked card in the features' plans has an id."
        : $"Makes the ticked cards of the {FeaturePlanCount} feature plans, each on its own board, in the order they unblock each other, with the new ids in their Blocked by lines.";
    public IReadOnlyList<string> AllCant => _all.Cant.Select(c => $"Can't be made yet: {c.Text}.").ToList();
    public bool HasAllCant => _all.Cant.Count > 0;
    public IReadOnlyList<string> AllOpenQuestions =>
        PlanStore.FeaturePlans(Plan, _plans).Prepend(Plan).Where(p => _all.Ordered.Any(r => r.Plan == p))
            .SelectMany(p => p.OpenQuestions.Select(q => $"{PlanScope.NameOf(p)}: {q.Question}")).ToList();
    public string AllOpenText => $"{AllOpenQuestions.Count} {(AllOpenQuestions.Count == 1 ? "question is" : "questions are")} still open in the plans that would get cards" +
                                 (ConfirmingAll ? ". Press again to make them anyway." : ".");
    public bool HasAllOpen => ShowMakeAll && AllOpenQuestions.Count > 0 && CanMakeAll;

    void RecheckAll()
    {
        if (!Plan.IsProject) return;
        var rows = PlanStore.AllRows(Plan, _plans);
        _allRows = rows.Count;
        _all = PlanMaking.Plan(Scope, rows);
        foreach (var n in new[] { nameof(FeaturePlanCount), nameof(ShowMakeAll), nameof(CanMakeAll), nameof(MakeAllText), nameof(MakeAllHint), nameof(AllCant),
                     nameof(HasAllCant), nameof(AllOpenQuestions), nameof(AllOpenText), nameof(HasAllOpen) })
            OnPropertyChanged(n);
    }

    [RelayCommand]
    async Task MakeAll()
    {
        if (!CanMakeAll) return;
        var result = await _owner.MakeAll(File, ConfirmingAll, skipBlocked: _all.Cant.Count > 0);
        ConfirmingAll = result.NeedsConfirm;
        RecheckAll();
    }

    IReadOnlyList<PlanDoc> _plans;
    PlanScope Scope => PlanScope.For(Plan, _plans);

    public PlanPage(DesignViewModel owner, PlanDoc plan, IReadOnlyDictionary<string, BoardCard> index, IReadOnlyList<AgentReport> reports,
        IReadOnlyList<PlanDoc>? plans = null, IReadOnlyList<PlanDoc>? sub = null)
    {
        _owner = owner;
        Plan = plan;
        _plans = plans ?? [];
        Unticked = owner.UntickedFor(plan.File, features: false, plan.Unticked);
        UntickedFeatures = owner.UntickedFor(plan.File, features: true, plan.UntickedFeatures);
        string raw;
        try { raw = owner.Files.ReadAllText(plan.File); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { raw = ""; }
        Goals = new PlanTextPart(owner, "Goals", PlanText.Section(raw, "Goals"), "What is different when it's done, a few lines.");
        var notDoing = new[] { "Not doing", "Non-goals", "Out of scope" }.FirstOrDefault(h => PlanText.Has(raw, h)) ?? "Not doing";
        NotDoing = new PlanTextPart(owner, notDoing, PlanText.Section(raw, notDoing), "What is out, so a card agent doesn't drift into it.") { Label = "Not doing" };
        Design = new PlanTextPart(owner, "Design", plan.Design, "The approach, the parts, what it builds on, risks.");
        Questions = plan.Questions.Select(q => new PlanQuestionRow(owner, q)).ToList();
        Features = plan.Features.Select(f => new PlanFeatureRow(owner, this, plan, f, _plans, index)).ToList();
        var ids = plan.Cards.Where(c => c.Made).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Log = reports.Where(r => ids.Contains(r.Card)).OrderByDescending(r => r.Date, StringComparer.Ordinal)
            .Select(r => new PlanLogRow(owner, r)).ToList();
        RefreshCards(plan, index, sub ?? []);
    }

    public void RefreshCards(PlanDoc plan, IReadOnlyDictionary<string, BoardCard> index, IReadOnlyList<PlanDoc> sub, IReadOnlyList<PlanDoc>? plans = null)
    {
        Plan = plan;
        if (plans is not null) _plans = plans;
        var scope = Scope;
        var want = plan.Cards.Select(c => new PlanCardRow(_owner, plan, c, index, this, scope))
            .Select(row => Cards.FirstOrDefault(old => old.Key == row.Key && old.Same(row)) ?? row).ToList();
        ListSync.Sync(Cards, want);
        OnPropertyChanged(nameof(HasCards));
        NotifyMake();
        RecheckAll();
        var (done, total) = DesignViewModel.Count(plan, index);
        var made = plan.Cards.Count(c => c.Made);
        var featurePlans = plan.IsProject ? plan.Features.Select(f => PlanStore.FeaturePlan(plan, f, _plans)).OfType<PlanDoc>().Distinct().ToList() : [];
        foreach (var fp in featurePlans)
        {
            var (d, t) = DesignViewModel.Count(fp, index);
            done += d; total += t; made += fp.Cards.Count(c => c.Made);
        }
        State = plan.Status == "agreed" && made > 0 ? (done == total && total > 0 ? "built" : "building") : plan.Status;
        int drafting = Features.Count(f => f.Drafting), proposed = Features.Count(f => f.Proposed);
        Summary = string.Join(" · ", new[]
        {
            $"{(plan.IsProject ? "Project" : "Feature")} plan",
            plan.IsProject && plan.Features.Count > 0 ? $"{featurePlans.Count} of {plan.Features.Count} features planned"
                + (drafting > 0 ? $", {drafting} drafting" : "") + (proposed > 0 ? $", {proposed} proposed" : "") : "",
            total == 0 ? (plan.IsProject ? "" : "no cards yet") : $"{made} of {total} cards made, {done} done",
        }.Where(s => s.Length > 0));
        ListSync.Sync(Needs, _owner.NeedsOf(plan, sub, index));
        OnPropertyChanged(nameof(HasNeeds));
        OnPropertyChanged(nameof(NeedsHeading));
    }

    [RelayCommand]
    void OpenBoard() { if (HasBoard) _owner.ShowBoard(Plan.Board); }
}

public sealed partial class PlanTextPart(DesignViewModel owner, string name, string markdown, string hint) : ObservableObject
{
    public string Name { get; } = name;
    public string Label { get; init; } = name;
    public string Hint { get; } = hint;
    public string Markdown { get; } = markdown.Trim();
    public bool IsEmpty => Markdown.Length == 0;
    public bool HasText => !IsEmpty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Reading))] public partial bool Editing { get; set; }
    public bool Reading => !Editing;
    [ObservableProperty] public partial string Draft { get; set; } = "";

    [RelayCommand]
    void Edit() { Draft = Markdown; Editing = true; }

    [RelayCommand]
    void Save()
    {
        Editing = false;
        if (Draft.Trim() == Markdown) return;
        if (!owner.Save(this, Draft)) Editing = true;
    }

    [RelayCommand]
    void Cancel() => Editing = false;
}

public sealed partial class PlanQuestionRow : ObservableObject
{
    readonly DesignViewModel _owner;
    public string Question { get; }
    public string Context { get; }
    public bool HasContext => Context.Length > 0;
    public string Answer { get; }
    public bool Answered => Answer.Length > 0;
    public bool ByAgent { get; }
    public string? DecidedCard { get; }
    public string Chosen { get; }
    public string DecidedText => $"Decided by {(DecidedCard is null ? "an agent" : DecidedCard + "'s agent")}: {Chosen}. Keep it, or change it and its card goes back with your answer.";
    public IReadOnlyList<PlanOptionRow> Options { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Asking))] public partial bool Changing { get; set; }
    public bool Asking => !Answered || Changing;
    [ObservableProperty] public partial string OwnAnswer { get; set; } = "";
    [ObservableProperty] public partial bool Highlighted { get; set; }

    public PlanQuestionRow(DesignViewModel owner, PlanQuestion q)
    {
        _owner = owner;
        Question = q.Question;
        Context = q.Context;
        Answer = q.Answer;
        ByAgent = q.ByAgent;
        DecidedCard = q.DecidedCard;
        Chosen = q.Pick;
        Options = q.Options.OrderByDescending(o => o.Recommended).Select(o => new PlanOptionRow(this, o)).ToList();
    }

    internal void Pick(string label) => _owner.Answer(this, label);

    [RelayCommand]
    void SendOwn() { if (!string.IsNullOrWhiteSpace(OwnAnswer)) _owner.Answer(this, OwnAnswer); }

    [RelayCommand]
    void Change() => Changing = !Changing;

    [RelayCommand]
    void Keep() => _owner.Keep(this);
}

public sealed partial class PlanOptionRow(PlanQuestionRow question, DecisionOption option)
{
    public string Label => option.Recommended ? option.Label + " (recommended)" : option.Label;
    public string Description => option.Description;
    public bool HasDescription => Description.Length > 0;
    public bool Recommended => option.Recommended;

    [RelayCommand]
    void Pick() => question.Pick(option.Label);
}

public sealed partial class PlanCardRow : ObservableObject
{
    readonly DesignViewModel _owner;
    readonly PlanPage? _page;
    public string Key { get; }
    public string Id { get; }
    [ObservableProperty] public partial bool Ticked { get; set; } = true;
    partial void OnTickedChanged(bool value) => _page?.TickChanged(this);
    public string Title { get; }
    public bool Made { get; }
    public bool Proposed => !Made;
    public string Heading => Made ? $"{Id}  {Title}" : Title;
    public string Description { get; }
    public string Where { get; }
    public string Done { get; }
    public bool HasWhere => Where.Length > 0;
    public bool HasDone => Done.Length > 0;
    public string Column { get; }
    public bool OnBoard { get; }
    public bool IsDone { get; }
    public string Agent { get; }
    public bool HasAgent => Agent.Length > 0;
    public string Blockers { get; }
    public bool HasBlockers => Blockers.Length > 0;
    public bool BlockerWarning { get; }
    public TicketScore? Quality { get; }
    public bool HasQuality => Quality is not null;
    public string Tip => Made ? $"Open {Id} on the board" : Quality?.Tip ?? "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCantMake), nameof(CantMakeText))] public partial string CantMake { get; set; } = "";
    public bool HasCantMake => CantMake.Length > 0;
    public string CantMakeText => "Can't be made yet: " + CantMake + ".";

    public PlanCardRow(DesignViewModel owner, PlanDoc plan, PlanCard card, IReadOnlyDictionary<string, BoardCard> index, PlanPage? page = null, PlanScope? scope = null)
    {
        _owner = owner;
        Ticked = page is null || !page.Unticked.Contains(card.Title);
        _page = page;
        Key = card.Made ? card.Id : "#" + card.Title;
        Id = card.Id;
        Title = card.Title;
        Made = card.Made;
        Description = card.Description;
        Where = card.Where.Replace("`", "");
        Done = card.Done.Replace("`", "");
        if (Made && index.TryGetValue(card.Id, out var b))
        {
            OnBoard = true;
            IsDone = b.Done;
            Column = b.Column + (plan.Board.Length > 0 && !b.Board.Equals(plan.Board, StringComparison.OrdinalIgnoreCase) ? $" · {b.Board}" : "");
            var open = Core.Boards.Blockers.Of(b.Card, index).Where(s => s.Shows).ToList();
            Blockers = string.Join(", ", open.Select(s => s.Chip));
            BlockerWarning = open.Any(s => s.IsWarning);
            Agent = owner.AgentFor?.Invoke(card.Id) is { } a ? $"✦ {a.StateText}" : "";
        }
        else if (Made)
        {
            Column = "not on any board";
            Blockers = Agent = "";
        }
        else
        {
            Column = "";
            Agent = "";
            Quality = card.Score;
            var refs = (scope ?? new PlanScope([plan])).BlockersOf(plan, card);
            var waits = refs.Select(b =>
            {
                if (b.Problem.Length > 0) return b.Problem;
                if (b.Id is { } id && index.TryGetValue(id, out var bc)) return Core.Boards.Blockers.IsCleared(bc) ? null : $"waits on {id}";
                if (b.Card is { } c) return $"waits on {(c.Made ? c.Id : c.Title)}" + (b.Plan != plan ? $" ({PlanScope.NameOf(b.Plan!)})" : "");
                return $"waits on {b.Text}";
            }).OfType<string>().ToList();
            Blockers = string.Join("; ", waits);
            BlockerWarning = refs.Any(b => b.Problem.Length > 0);
        }
    }

    internal bool Same(PlanCardRow o) =>
        Title == o.Title && Column == o.Column && Agent == o.Agent && Blockers == o.Blockers && Description == o.Description
        && Where == o.Where && Done == o.Done && Quality?.Stars == o.Quality?.Stars;

    [RelayCommand]
    void Open() { if (Made) _owner.ShowCard(Id); }
}

public sealed partial class PlanFeatureRow : ObservableObject
{
    readonly DesignViewModel _owner;
    readonly PlanPage? _page;
    public string Title { get; }
    public string Description { get; }
    public bool HasDescription => Description.Length > 0;
    public PlanDoc? Plan { get; }
    public bool HasPlan => Plan is not null;
    public bool Drafting { get; }
    public bool Proposed => !HasPlan && !Drafting;
    public string State { get; }
    [ObservableProperty] public partial bool Ticked { get; set; } = true;
    partial void OnTickedChanged(bool value) => _page?.FeatureTickChanged(this);
    public string Tip => HasPlan ? $"Open the plan for {Title}" : Drafting ? "A planner is drafting its plan" : "Tick it and press Draft to have a planner draft its plan";

    public PlanFeatureRow(DesignViewModel owner, PlanPage? page, PlanDoc project, PlanFeature feature, IReadOnlyList<PlanDoc> plans,
        IReadOnlyDictionary<string, BoardCard> index)
    {
        _owner = owner;
        Title = feature.Title;
        Description = feature.Description;
        Ticked = page is null || !page.UntickedFeatures.Contains(feature.Title);
        _page = page;
        Plan = PlanStore.FeaturePlan(project, feature, plans);
        Drafting = Plan is null && feature.LinkSlug.Length > 0 && owner.IsDraftingPlan(feature.LinkSlug);
        if (Plan is { } p)
        {
            var (done, total) = DesignViewModel.Count(p, index);
            State = p.Status + (total > 0 ? $" · {done}/{total} cards done" : " · no cards yet");
        }
        else State = Drafting ? "drafting" : "proposed";
    }

    [RelayCommand]
    void Open() { if (Plan is { } p) _owner.ShowPlan(p.Slug); }
}

public sealed partial class PlanNeedRow(DesignViewModel owner, PlanNeed need, string from, bool planner = false)
{
    public PlanNeed Need { get; } = need;
    public bool Planner { get; } = planner;
    public string Text => from.Length > 0 ? $"{from}: {Need.Text}" : Need.Text;
    public string Kind => Planner ? "planner" : Need.Kind switch
    {
        PlanNeedKind.Question => "question",
        PlanNeedKind.Decided => "agent's choice",
        PlanNeedKind.Decision => "decision",
        _ => "to check",
    };
    public bool OpensCard => !Planner && Need.Card is not null && Need.Kind is PlanNeedKind.Decision or PlanNeedKind.Qa;
    public string Tip => Planner ? "Show the planner's question in its chat" : OpensCard ? $"Open {Need.Card} on the board" : "Go to the question";

    [RelayCommand]
    void Open() => owner.OpenNeed(this);
}

public sealed partial class PlanLogRow(DesignViewModel owner, AgentReport report)
{
    public string Text => $"{report.Card}  {report.Title}";
    public string Meta => $"{report.Date} · {(report.Qa ? "QA report" : report.Cnr ? "could not reproduce" : report.Investigation ? "finding" : "done report")}";

    [RelayCommand]
    void Open() => owner.ShowReport(report.File);
}

public static class PlanText
{
    public static bool Has(string text, string part) =>
        text.Replace("\r\n", "\n").Split('\n').Any(l => l.StartsWith("## ", StringComparison.Ordinal) && Heading(l).Equals(part, StringComparison.OrdinalIgnoreCase));

    static string Heading(string line) => line[3..].Trim().TrimEnd('#').Trim();

    public static string Section(string text, string part)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var start = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## ", StringComparison.Ordinal)) continue;
            if (start >= 0) return string.Join("\n", lines[start..i]).Trim();
            if (Heading(lines[i]).Equals(part, StringComparison.OrdinalIgnoreCase)) start = i + 1;
        }
        return start >= 0 ? string.Join("\n", lines[start..]).Trim() : "";
    }
}
