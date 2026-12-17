using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class TokenBreakdownViewModel : ObservableObject
{
    public const double BarWidth = 90;
    public const int Top = 5;

    readonly TokenLedger _ledger;
    readonly UsageMeter _meter;
    int _reads;

    readonly TimeProvider _clock;
    readonly IUiThread _ui;
    public TokenBreakdownViewModel(TokenLedger? ledger = null, UsageMeter? meter = null, TimeProvider? clock = null, IUiThread? ui = null)
    {
        _clock = clock ?? TimeProvider.System;
        _ui = ui ?? UiThreads.Real;
        _ledger = ledger ?? TokenLedger.Shared;
        _meter = meter ?? UsageMeter.Shared;
        Period = Periods[0];
    }

    public IReadOnlyList<TokenPeriod> Periods { get; } =
    [
        new(TokenBreakdown.Window, "5-hour window"),
        new(TokenBreakdown.Today, "Today"),
        new(TokenBreakdown.Week, "Week"),
    ];

    [ObservableProperty] public partial TokenPeriod Period { get; set; }
    partial void OnPeriodChanged(TokenPeriod value) => Load();

    public ObservableCollection<TokenGroupViewModel> Groups { get; } = [];
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial bool Loading { get; set; }
    [ObservableProperty] public partial bool Empty { get; set; }

    public Func<string, string, string?, bool>? OpenAgent { get; set; }
    public Func<string, bool>? OpenCard { get; set; }
    public event Action? Opened;

    [RelayCommand]
    public void Load()
    {
        var read = ++_reads;
        Loading = true;
        var now = (_clock).GetLocalNow();
        var period = Period.Key;
        var since = TokenBreakdown.Start(period, now, _meter);
        Task.Run(() =>
        {
            var entries = _ledger.Since(since);
            return (entries, groups: TokenBreakdown.Groupings.Select(by => (by, rows: TokenBreakdown.Group(entries, by))).ToList());
        }).ContinueWith(t => _ui.Post(() =>
        {
            if (read != _reads) return;
            Loading = false;
            if (!t.IsCompletedSuccessfully) { Summary = "Couldn't read the token ledger."; return; }
            Show(t.Result.entries, t.Result.groups, since, now);
        }), TaskScheduler.Default);
    }

    void Show(List<TokenEntry> entries, List<(string by, List<TokenRow> rows)> groups, DateTimeOffset since, DateTimeOffset now)
    {
        Empty = entries.Count == 0;
        var tokens = entries.Sum(e => e.Tokens);
        var cost = entries.Sum(e => e.Cost);
        var from = since.ToLocalTime();
        var when = from.Date == now.ToLocalTime().Date ? from.ToString("HH:mm", CultureInfo.InvariantCulture) : from.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
        Summary = Empty
            ? $"No agent turns since {when}."
            : $"{TokenBreakdown.Count(tokens)} tokens in {entries.Count} turn{(entries.Count == 1 ? "" : "s")} since {when}, {Money(cost)} at API prices.";
        var shown = groups
            .Where(g => g.rows.Count > 0 && !(g.rows.Count == 1 && g.rows[0].Key.Length == 0))
            .Select(g => new TokenGroupViewModel(Title(g.by), g.by, g.rows.Select(r => new TokenRowViewModel(r, g.by, this)).ToList()))
            .ToList();
        Groups.Clear();
        foreach (var g in shown) Groups.Add(g);
    }

    static string Title(string by) => by switch
    {
        TokenBreakdown.ByProject => "Projects",
        TokenBreakdown.ByAgent => "Agents",
        TokenBreakdown.ByQueue => "Queues",
        TokenBreakdown.ByCard => "Cards",
        TokenBreakdown.ByKind => "Kinds of agent",
        _ => "Models",
    };

    internal static string Money(double usd) => usd >= 10 ? $"${usd:0}" : $"${usd:0.00}";

    internal void Open(TokenRowViewModel row)
    {
        var r = row.Row;
        switch (row.By)
        {
            case TokenBreakdown.ByAgent when r.Key.Length > 0:
                if (OpenAgent?.Invoke(r.Project ?? "", r.Key, r.Kind) != true) { row.Gone = "no longer listed"; return; }
                break;
            case TokenBreakdown.ByCard when r.Key.Length > 0:
                if (OpenCard?.Invoke(r.Key) != true) { row.Gone = "no board has it"; return; }
                break;
            default: return;
        }
        Opened?.Invoke();
    }
}

public sealed record TokenPeriod(string Key, string Label)
{
    public override string ToString() => Label;
}

public partial class TokenGroupViewModel : ObservableObject
{
    readonly List<TokenRowViewModel> _all;

    public TokenGroupViewModel(string title, string by, List<TokenRowViewModel> rows)
    {
        Title = title;
        By = by;
        _all = rows;
        foreach (var r in rows.Take(TokenBreakdownViewModel.Top)) Rows.Add(r);
    }

    public string Title { get; }
    public string By { get; }
    public ObservableCollection<TokenRowViewModel> Rows { get; } = [];
    public int More => _all.Count - Rows.Count;
    public bool HasMore => More > 0;
    public string MoreLabel => $"Show all {_all.Count}";

    [RelayCommand]
    void ShowAll()
    {
        foreach (var r in _all.Skip(Rows.Count)) Rows.Add(r);
        OnPropertyChanged(nameof(More));
        OnPropertyChanged(nameof(HasMore));
    }
}

public partial class TokenRowViewModel(TokenRow row, string by, TokenBreakdownViewModel owner) : ObservableObject
{
    public TokenRow Row { get; } = row;
    public string By { get; } = by;
    public string Label => Row.Label;
    public string? Detail => Row.Detail;
    public bool HasDetail => !string.IsNullOrEmpty(Row.Detail);
    public string Share => Row.Share >= 0.995 ? "100%" : Row.Share < 0.005 ? "<1%" : $"{Row.Share * 100:0}%";
    public double BarFill => Math.Max(2, Math.Round(TokenBreakdownViewModel.BarWidth * Row.Share));
    public string Amount => $"{TokenBreakdown.Count(Row.Tokens)} · {Row.Turns} turn{(Row.Turns == 1 ? "" : "s")}";
    public string Tip => $"{Row.Tokens:N0} tokens in {Row.Turns} turn{(Row.Turns == 1 ? "" : "s")}, {TokenBreakdownViewModel.Money(Row.Cost)} at API prices"
        + (CanOpen ? (By == TokenBreakdown.ByCard ? ". Click to open the card." : ". Click to open the agent.") : "");
    public bool CanOpen => Row.Key.Length > 0 && By is TokenBreakdown.ByAgent or TokenBreakdown.ByCard;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasGone))] public partial string Gone { get; set; } = "";
    public bool HasGone => Gone.Length > 0;

    [RelayCommand]
    void Open() => owner.Open(this);
}
