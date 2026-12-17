using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Darg.Mobile.ViewModels;

public sealed partial class BoardSectionViewModel : ObservableObject
{
    public delegate Task<JsonNode?> ApiCall(string command, object? args);

    readonly ApiCall _call;
    readonly string _project;
    List<JsonObject> _boards = [];

    public ObservableCollection<string> Boards { get; } = [];
    public ObservableCollection<PhoneList> Lists { get; } = [];

    [ObservableProperty] string? _board;
    [ObservableProperty] int _listIndex = -1;
    [ObservableProperty] PhoneList? _current;
    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _bad;
    [ObservableProperty] bool _busy;

    [ObservableProperty] PhoneCardDetail? _open;

    [ObservableProperty] PhoneCard? _moving;
    public ObservableCollection<PhoneList> MoveTargets { get; } = [];

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(QuickAddCommand))] string _quickTitle = "";

    public bool HasBoards => Boards.Count > 1;
    public bool SheetUp => Moving is not null;

    public BoardSectionViewModel(ApiCall call, string project)
    {
        _call = call;
        _project = project;
    }

    [RelayCommand]
    public async Task Refresh()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var reply = await _call("boards", new { project = _project });
            _boards = (reply as JsonArray ?? []).OfType<JsonObject>().ToList();
            var names = _boards.Select(b => (string?)b["name"] ?? "").ToList();
            Sync(Boards, names);
            OnPropertyChanged(nameof(HasBoards));
            var keep = Board is { } b && names.Contains(b) ? b : names.FirstOrDefault(n => _boards.Any(x => (string?)x["name"] == n && (bool?)x["inbox"] == true)) ?? names.FirstOrDefault();
            if (keep != Board) Board = keep;
            else Fill();
            if (_boards.Count == 0) Say("This project has no boards.");
            else if (Bad) Say("");
        }
        catch (DargClientException e) { Say(e.Message, bad: true); }
        finally { Busy = false; }
    }

    partial void OnBoardChanged(string? value) => Fill(fresh: true);

    void Fill(bool fresh = false)
    {
        var board = _boards.FirstOrDefault(b => (string?)b["name"] == Board);
        var was = fresh ? null : Current?.Id;
        var lists = (board?["lists"] as JsonArray ?? []).OfType<JsonObject>().Select(PhoneList.From).ToList();
        if (Lists.Select(l => l.Id).SequenceEqual(lists.Select(l => l.Id)))
            for (var i = 0; i < lists.Count; i++) Lists[i].Take(lists[i]);
        else
        {
            Lists.Clear();
            foreach (var l in lists) Lists.Add(l);
        }
        var at = was is null ? -1 : Lists.ToList().FindIndex(l => l.Id == was);
        if (at < 0) at = Lists.ToList().FindIndex(l => l.Kind == "backlog" && l.Cards.Count > 0);
        if (at < 0) at = Lists.ToList().FindIndex(l => l.Cards.Count > 0);
        if (at < 0) at = Lists.Count > 0 ? 0 : -1;
        if (ListIndex == at) OnListIndexChanged(at);
        else ListIndex = at;
    }

    partial void OnListIndexChanged(int value)
    {
        Current = value >= 0 && value < Lists.Count ? Lists[value] : null;
        foreach (var l in Lists) l.On = l == Current;
    }

    [RelayCommand]
    void ShowList(PhoneList list) => ListIndex = Lists.IndexOf(list);

    [RelayCommand]
    void Next() { if (ListIndex < Lists.Count - 1) ListIndex++; }

    [RelayCommand]
    void Previous() { if (ListIndex > 0) ListIndex--; }

    [RelayCommand]
    public async Task OpenCard(PhoneCard card)
    {
        if (Moving is not null) return;
        Open = new PhoneCardDetail(card, Current?.Name ?? "");
        try
        {
            if (await _call("card", new { project = _project, id = card.Id }) is JsonObject full) Open?.Fill(full);
        }
        catch (DargClientException e) { if (Open?.Card == card) Open.Body = e.Message; }
    }

    [RelayCommand]
    void CloseCard() => Open = null;

    [RelayCommand]
    public void StartMove(PhoneCard card)
    {
        Moving = card;
        Sync(MoveTargets, Lists.Where(l => !l.Cards.Any(c => c.Id == card.Id)).ToList());
    }

    partial void OnMovingChanged(PhoneCard? value) => OnPropertyChanged(nameof(SheetUp));

    [RelayCommand]
    void CancelMove() => Moving = null;

    [RelayCommand]
    public async Task MoveTo(PhoneList list)
    {
        if (Moving is not { } card) return;
        Moving = null;
        try
        {
            await _call("move-card", new { project = _project, card = card.Id, column = list.Id });
            Say($"Moved {card.Id} to {list.Name}.", bad: false);
            if (Open?.Card.Id == card.Id) Open.Column = list.Name;
        }
        catch (DargClientException e) { Say(e.Message, bad: true); return; }
        await Refresh();
    }

    bool CanQuickAdd() => QuickTitle.Trim().Length > 0 && Current is not null && Board is not null;

    [RelayCommand(CanExecute = nameof(CanQuickAdd))]
    public async Task QuickAdd()
    {
        if (Current is not { } list || Board is not { } board) return;
        var title = QuickTitle.Trim();
        if (title.Length == 0) return;
        try
        {
            var reply = await _call("new-card", new { project = _project, title, board, column = list.Id });
            QuickTitle = "";
            Say($"Added {(string?)reply?["id"] ?? "the card"} to {list.Name}.", bad: false);
        }
        catch (DargClientException e) { Say(e.Message, bad: true); return; }
        await Refresh();
    }

    partial void OnCurrentChanged(PhoneList? value) => QuickAddCommand.NotifyCanExecuteChanged();

    public bool HandleBack()
    {
        if (Moving is not null) { Moving = null; return true; }
        if (Open is not null) { Open = null; return true; }
        return false;
    }

    void Say(string text, bool bad = false) { Status = text; Bad = bad; }

    static void Sync<T>(ObservableCollection<T> shown, IReadOnlyList<T> want)
    {
        if (shown.SequenceEqual(want)) return;
        shown.Clear();
        foreach (var x in want) shown.Add(x);
    }
}

public sealed partial class PhoneList : ObservableObject
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public ObservableCollection<PhoneCard> Cards { get; } = [];

    [ObservableProperty] bool _on;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Label))] int _count;

    public string Label => $"{Name} {Count}";
    public bool Empty => Cards.Count == 0;

    public static PhoneList From(JsonObject o)
    {
        var l = new PhoneList { Id = (string?)o["id"] ?? "", Name = (string?)o["name"] ?? "", Kind = (string?)o["kind"] ?? "" };
        foreach (var c in (o["cards"] as JsonArray ?? []).OfType<JsonObject>()) l.Cards.Add(PhoneCard.From(c));
        l.Count = l.Cards.Count;
        return l;
    }

    public void Take(PhoneList fresh)
    {
        var want = fresh.Cards.ToList();
        for (var i = Cards.Count - 1; i >= 0; i--)
            if (!want.Any(w => w == Cards[i])) Cards.RemoveAt(i);
        for (var i = 0; i < want.Count; i++)
        {
            if (i < Cards.Count && Cards[i] == want[i]) continue;
            var old = Cards.IndexOf(want[i]);
            if (old >= 0) Cards.Move(old, i); else Cards.Insert(i, want[i]);
        }
        Count = Cards.Count;
        OnPropertyChanged(nameof(Empty));
    }
}

public sealed record PhoneCard(string Id, string Title, string Type, string Labels, string Priority, int Quality, string Agent, string Blockers = "")
{
    public bool HasBlockers => Blockers.Length > 0;

    public bool IsBug => Type.Equals("Bug", StringComparison.OrdinalIgnoreCase);
    public bool IsStory => Type.Equals("Story", StringComparison.OrdinalIgnoreCase);
    public bool HasLabels => Labels.Length > 0;
    public bool HasAgent => Agent.Length > 0;

    public string Meta => string.Join(" · ", new[] { Type, Priority, Labels }.Where(s => s.Length > 0));

    public bool IsFair => Quality == 2;
    public bool IsGood => Quality >= 3;

    public string Star => $"★{Quality}";

    public static PhoneCard From(JsonObject c) => new(
        (string?)c["id"] ?? "", (string?)c["title"] ?? "", (string?)c["type"] ?? "",
        string.Join(", ", (c["labels"] as JsonArray ?? []).Select(x => x?.ToString() ?? "").Where(x => x.Length > 0)),
        (string?)c["priority"] ?? "", (int?)c["quality"] ?? 0,
        c["agent"] is JsonObject a ? (string?)a["state"] ?? "agent" : "",
        string.Join(" · ", (c["blockedBy"] as JsonArray ?? []).OfType<JsonObject>().Select(Chip).OfType<string>()));

    static string? Chip(JsonObject b)
    {
        var id = (string?)b["id"] ?? "";
        bool found = (bool?)b["found"] ?? false, cleared = (bool?)b["cleared"] ?? false, cycle = (bool?)b["cycle"] ?? false;
        if (cleared && found && !cycle) return null;
        return !found ? $"{id}: no such card" : cycle ? $"{id}: a cycle" : $"waits on {id}";
    }
}

public sealed partial class PhoneCardDetail(PhoneCard card, string column) : ObservableObject
{
    public PhoneCard Card { get; } = card;
    public string Heading => $"{Card.Id}: {Card.Title}";

    [ObservableProperty] string _column = column;
    [ObservableProperty] string _body = "Loading…";
    [ObservableProperty] string _decision = "";

    public bool HasDecision => Decision.Length > 0;

    internal void Fill(JsonObject full)
    {
        Body = BodyOf((string?)full["text"] ?? "");
        if (full["decision"] is JsonObject d)
        {
            var options = (d["options"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(o => $"• {(string?)o["label"]}{((bool?)o["recommended"] == true ? " (recommended)" : "")}: {(string?)o["means"]}");
            Decision = $"{(string?)d["question"]}\n" + string.Join("\n", options);
            OnPropertyChanged(nameof(HasDecision));
        }
    }

    public static string BodyOf(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var start = lines.FindIndex(l => l.StartsWith("## ", StringComparison.Ordinal));
        if (start < 0) start = lines.FindIndex(l => l.Length > 0 && !l.StartsWith("# ", StringComparison.Ordinal) && !l.StartsWith("- **", StringComparison.Ordinal));
        if (start < 0) return "";
        var body = string.Join("\n", lines.Skip(start)).Trim();
        if (body == "## Description" || body.StartsWith("## Description\n", StringComparison.Ordinal)) body = body["## Description".Length..].TrimStart('\n');
        return body.Length > 0 ? body : "(no description)";
    }
}
