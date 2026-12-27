using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class UsageViewModel : ObservableObject
{
    public const double BarWidth = 64;
    readonly UsageMeter _meter;
    readonly IUiTimer _tick;
    readonly TimeProvider _clock;
    readonly IUiThread _ui;
    readonly WorkTimer? _work;
    bool _reading;

    public UsageViewModel(DesktopSeams services, UsageMeter? meter = null, TimeProvider? clock = null, IUiTimers? timers = null, IUiThread? ui = null)
    {
        _work = WorkTimer.FromConfig(services.Home, services.Files);
        var instance = services.InstanceFolder;
        _clock = clock ?? TimeProvider.System;
        _ui = ui ?? UiThreads.Real;
        _meter = meter ?? UsageMeter.Shared;
        _meterChanged = () => _ui.Post(Refresh);
        _meter.Changed += _meterChanged;
        _meter.Attach(instance, services.Files);
        TokenLedger.Shared.Attach(instance, services.Files, _clock.GetLocalNow());
        Breakdown = new TokenBreakdownViewModel(meter: _meter, clock: _clock);
        _tick = (timers ?? UiTimers.Real).Create(TimeSpan.FromSeconds(20), () => { Refresh(); ReadWork(); });
        _tick.Start();
        Refresh();
        ReadWork();
        TokenSaver.Load(instance, services.Files);
        IdleClose.Load(instance, services.Files);
        AgentCap.LoadInstance(instance, services.Files);
        OptimiseTokens = TokenSaver.On;
    }

    readonly Action _meterChanged;

    public TokenBreakdownViewModel Breakdown { get; }

    public void Stop()
    {
        _meter.Changed -= _meterChanged;
        _tick.Stop();
    }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OptimiseTip))] [NotifyPropertyChangedFor(nameof(OptimiseLabel))] public partial bool OptimiseTokens { get; set; }
    public Action<bool>? OptimiseChanged { get; set; }
    partial void OnOptimiseTokensChanged(bool value) => OptimiseChanged?.Invoke(value);
    public string OptimiseLabel => OptimiseTokens ? "🍃 Optimise tokens: ON" : "🍃 Optimise tokens: off";
    public string OptimiseTip => (OptimiseTokens ? "On. " : "Off. ") + TokenSaver.Tip;

    [ObservableProperty] public partial string Today { get; set; } = "";
    [ObservableProperty] public partial string TodayTip { get; set; } = "";

    void ReadWork()
    {
        if (_work is null || _reading) return;
        _reading = true;
        var now = _clock.GetLocalNow();
        Task.Run(() => _work.Today(now)).ContinueWith(t =>
        {
            _ui.Post(() =>
            {
                _reading = false;
                if (t.IsCompletedSuccessfully) ShowWork(t.Result, now);
            });
        }, TaskScheduler.Default);
    }

    void ShowWork(WorkDay d, DateTimeOffset now)
    {
        Today = $"today {(d.Active < TimeSpan.FromMinutes(1) ? "0m" : UsageMeter.Span(d.Active))}";
        TodayTip = $"Claude time today (since {WorkTimer.DayStart(now).ToLocalTime():HH:mm}): {UsageMeter.Span(d.Active)} active, "
            + $"of which {UsageMeter.Span(d.Busy)} with a session mid-turn and the rest gaps under {d.BreakAfter.TotalMinutes:0} min between turns. "
            + $"{d.Turns} turns in {d.Sessions} sessions, yours and agents' alike; sessions running at once count once. "
            + (d.Working ? "A turn is running now. " : "")
            + "From claude-code-timer's timings.";
    }

    [ObservableProperty] public partial bool Visible { get; set; }
    [ObservableProperty] public partial double FillWidth { get; set; }
    [ObservableProperty] public partial string Percent { get; set; } = "";
    [ObservableProperty] public partial string Timer { get; set; } = "";
    [ObservableProperty] public partial string Week { get; set; } = "";
    [ObservableProperty] public partial bool High { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Opacity))] public partial bool Stale { get; set; }
    public double Opacity => Stale ? 0.55 : 1;
    [ObservableProperty] public partial string Tip { get; set; } = "";

    void Refresh()
    {
        using var timing = StallWatch.Shared.Section("Usage.Refresh");
        var now = _clock.GetLocalNow();
        var five = _meter.Window(UsageWindow.FiveHour);
        var week = _meter.Window(UsageWindow.Week);
        Visible = five is not null || week is not null;
        if (!Visible) return;

        var fiveUsed = five?.UsedAt(now) ?? 0;
        var weekUsed = week?.UsedAt(now) ?? 0;
        FillWidth = Math.Round(BarWidth * fiveUsed);
        Percent = $"{fiveUsed * 100:0}%";
        Timer = five?.ResetsAt is { } r && r > now ? UsageMeter.Countdown(r, now) : "";
        Week = week is null ? "" : $"wk {weekUsed * 100:0}%";
        var outOfUsage = (five is { Status: "rejected" } && fiveUsed > 0) || (week is { Status: "rejected" } && weekUsed > 0);
        High = outOfUsage || fiveUsed >= 0.8 || weekUsed >= 0.8;
        Stale = _meter.SeenAt is not { } seen || now - seen > TimeSpan.FromHours(1);

        var lines = new List<string>();
        if (five is not null) lines.Add(Line("5-hour window", five, fiveUsed, now));
        if (week is not null) lines.Add(Line("Week", week, weekUsed, now));
        if (_meter.SeenAt is { } at)
            lines.Add($"As of {UsageMeter.Ago(at, now)}: the last turn any of Darg's agents took. Use in a terminal shows here after Darg's next turn.");
        lines.Add("Click for where the tokens went.");
        Tip = string.Join("\n", lines);
    }

    static string Line(string name, UsageWindow w, double used, DateTimeOffset now) =>
        w.ResetsAt is not { } r ? $"{name}: {used * 100:0}% used"
        : r <= now ? $"{name}: reset at {UsageMeter.When(r, now)}"
        : $"{name}: {used * 100:0}% used{(w.Status == "rejected" ? " (limit hit)" : "")}, resets {UsageMeter.When(r, now)} (in {UsageMeter.Countdown(r, now)})";
}
