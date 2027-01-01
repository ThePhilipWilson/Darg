using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Mobile.ViewModels;

public static class NeedsYouCalls
{
    public static async Task<IReadOnlyList<NeedsYouItem>> NeedsYou(this DargClient client, CancellationToken ct = default) =>
        NeedsYouItem.List(await client.Call("needs-you", null, ct));

    public static async Task<string> CatchUp(this DargClient client, string? since, CancellationToken ct = default)
    {
        var o = new JsonObject();
        if (since is not null) o["since"] = since;
        return (await client.Call("catch-up", o, ct) as JsonObject)?["text"]?.GetValue<string>() ?? "";
    }

    public static Task<JsonNode?> AnswerQuestion(this DargClient client, string agent, int at, IReadOnlyDictionary<string, string> answers, CancellationToken ct = default)
    {
        var o = new JsonObject();
        foreach (var (q, a) in answers) o[q] = a;
        return client.Call("answer", new JsonObject { ["id"] = agent, ["at"] = at, ["answers"] = o }, ct);
    }

    public static Task<JsonNode?> AnswerPermission(this DargClient client, string agent, int at, bool allow, CancellationToken ct = default) =>
        client.Call("answer", new { id = agent, at, allow }, ct);

    public static Task<JsonNode?> Decide(this DargClient client, string project, string card, string answer, string notes = "", CancellationToken ct = default) =>
        client.Call("decide", new { project, card, answer, notes }, ct);
}

public sealed partial class NeedsYouViewModel(ShellViewModel shell, IReadOnlyList<ProjectInfo>? projects = null) : PageViewModel
{
    public override string Title => "Needs you";

    public ObservableCollection<NeedViewModel> Items { get; } = [];

    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _bad;
    [ObservableProperty] bool _busy;
    [ObservableProperty] bool _empty;

    readonly HashSet<string> _answered = [];

    string? _since;
    bool _sinceRead;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCatchUp))] string _catchUp = "";
    public bool HasCatchUp => CatchUp.Length > 0;

    internal DargClient? Client => shell.Client;

    public string Where => shell.Client?.Connection.Address ?? "";

    internal void Fill(IReadOnlyList<NeedsYouItem> items)
    {
        _answered.IntersectWith(items.Select(x => x.Key));
        var want = items.Where(x => !_answered.Contains(x.Key)).ToList();
        for (var i = Items.Count - 1; i >= 0; i--)
            if (!want.Any(x => x.Key == Items[i].Key)) Items.RemoveAt(i);
        for (var i = 0; i < want.Count; i++)
        {
            var at = IndexOf(want[i].Key);
            if (at < 0) Items.Insert(i, new NeedViewModel(this, want[i]));
            else if (at != i) Items.Move(at, i);
        }
        Empty = Items.Count == 0;
    }

    int IndexOf(string key)
    {
        for (var i = 0; i < Items.Count; i++) if (Items[i].Key == key) return i;
        return -1;
    }

    [RelayCommand]
    public async Task Refresh()
    {
        if (shell.Client is not { } client || Busy) return;
        Busy = true;
        try
        {
            Fill(await client.NeedsYou());
            Bad = false; Status = "";
            await LoadCatchUp(client);
        }
        catch (DargClientException e) { Bad = true; Status = e.Message; }
        finally { Busy = false; }
    }

    async Task LoadCatchUp(DargClient client)
    {
        if (!_sinceRead) { _since = shell.Data.LoadSeen(); _sinceRead = true; shell.Data.SaveSeen(DateTime.Now); }
        try { CatchUp = await client.CatchUp(_since); }
        catch (DargClientException) { CatchUp = ""; }
    }

    public Task Poll() => Refresh();

    [RelayCommand]
    void OpenProjects()
    {
        var page = new ProjectsViewModel(shell);
        shell.Show(page);
        if (projects is not null) { page.Fill(projects); projects = null; }
        else _ = page.Refresh();
    }

    internal void Answered(NeedViewModel row)
    {
        _answered.Add(row.Key);
        Items.Remove(row);
        Empty = Items.Count == 0;
    }
}

public sealed partial class NeedViewModel : ObservableObject
{
    readonly NeedsYouViewModel _owner;

    public NeedsYouItem Item { get; }
    public string Key => Item.Key;
    public IReadOnlyList<NeedQuestionViewModel> Questions { get; }

    public bool IsQuestion => Item.Kind == NeedKind.Question;
    public bool IsPermission => Item.Kind == NeedKind.Permission;
    public bool IsDecision => Item.Kind == NeedKind.Decision;

    public string Kicker => Item.Kind switch
    {
        NeedKind.Decision => $"Decision · {Item.ProjectName} · {Item.Card}",
        NeedKind.Permission => $"Permission · {Item.ProjectName} · {Item.AgentName}",
        _ => $"Question · {Item.ProjectName} · {Item.AgentName}",
    };

    public string About => Item.Kind == NeedKind.Decision ? Item.CardTitle ?? ""
        : Item.Card is { } c ? $"{c}{(Item.CardTitle is { Length: > 0 } t ? ": " + t : "")}" : "";

    public bool HasAbout => About.Length > 0;
    public bool HasDetail => Item.Detail.Length > 0;

    public string Heading => Item.Kind == NeedKind.Question ? "" : Item.Title;
    public bool HasHeading => Heading.Length > 0;

    public bool NeedsSend => IsQuestion && (Questions.Count > 1 || Questions.Any(q => q.MultiSelect));

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendCommand))] bool _sending;
    [ObservableProperty] string _error = "";
    [ObservableProperty] string _notes = "";

    public NeedViewModel(NeedsYouViewModel owner, NeedsYouItem item)
    {
        _owner = owner;
        Item = item;
        Questions = item.Questions.Select(q => new NeedQuestionViewModel(this, q, item.Kind == NeedKind.Decision)).ToList();
    }

    internal void Picked(NeedQuestionViewModel q)
    {
        SendCommand.NotifyCanExecuteChanged();
        if (!NeedsSend && !q.MultiSelect && q.Chosen is { } label)
            _ = IsDecision ? Decide(label) : SendAnswers();
    }

    bool CanSend() => !Sending && Questions.All(q => q.Answer.Length > 0);

    [RelayCommand(CanExecute = nameof(CanSend))]
    Task Send() => SendAnswers();

    async Task SendAnswers() => await Run(c => c.AnswerQuestion(Item.Agent!, Item.At, Questions.ToDictionary(q => q.Question.Question, q => q.Answer)));

    [RelayCommand]
    Task Allow() => Run(c => c.AnswerPermission(Item.Agent!, Item.At, true));

    [RelayCommand]
    Task Deny() => Run(c => c.AnswerPermission(Item.Agent!, Item.At, false));

    Task Decide(string label) => Run(c => c.Decide(Item.Project, Item.Card!, label, Notes.Trim()));

    async Task Run(Func<DargClient, Task<JsonNode?>> call)
    {
        if (_owner.Client is not { } client || Sending) return;
        Sending = true; Error = "";
        try
        {
            await call(client);
            _owner.Answered(this);
        }
        catch (DargClientException e)
        {
            Error = e.Message;
            foreach (var q in Questions) q.Clear();
        }
        finally { Sending = false; }
    }
}

public sealed partial class NeedQuestionViewModel : ObservableObject
{
    readonly NeedViewModel _row;

    public NeedQuestion Question { get; }
    public bool MultiSelect => Question.MultiSelect;
    public IReadOnlyList<NeedChoiceViewModel> Options { get; }

    public string Text { get; }
    public bool HasText => Text.Length > 0;
    public string Header => Question.Header;
    public bool HasHeader => Header.Length > 0;

    [ObservableProperty] string? _chosen;

    public string Answer => MultiSelect ? string.Join(", ", Options.Where(o => o.On).Select(o => o.Option.Label)) : Chosen ?? "";

    public NeedQuestionViewModel(NeedViewModel row, NeedQuestion question, bool isDecision)
    {
        _row = row;
        Question = question;
        Text = isDecision ? "" : question.Question;
        Options = question.Options.Select(o => new NeedChoiceViewModel(this, o)).ToList();
    }

    internal void Tap(NeedChoiceViewModel choice)
    {
        if (MultiSelect) choice.On = !choice.On;
        else
        {
            foreach (var o in Options) o.On = o == choice;
            Chosen = choice.Option.Label;
        }
        _row.Picked(this);
    }

    internal void Clear()
    {
        if (MultiSelect) return;
        foreach (var o in Options) o.On = false;
        Chosen = null;
    }
}

public sealed partial class NeedChoiceViewModel(NeedQuestionViewModel question, NeedOption option) : ObservableObject
{
    public NeedOption Option { get; } = option;
    public string Label => Option.Label;
    public string Description => Option.Description;
    public bool HasDescription => Description.Length > 0;
    public bool Recommended => Option.Recommended;

    public string ActionText => Option.Action switch
    {
        "done" => "→ done", "back" => "→ send back", "stay" => "→ stays", "agent" => "→ to the agent", _ => "",
    };

    public bool HasAction => ActionText.Length > 0;

    [ObservableProperty] bool _on;

    [RelayCommand]
    void Tap() => question.Tap(this);
}
