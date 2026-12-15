using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The usage bar and timers in the header (WOR-0069): how much of the 5-hour window is used and how
/// long until it resets, with the week beside it, fed by <see cref="UsageMeter.Shared"/>, which every agent
/// turn updates (the countdown ticks on its own between turns); and today's Claude time from
/// claude-code-timer's timings (<see cref="WorkTimer"/>), when that is installed.</summary>
public partial class UsageViewModel : ObservableObject
{
    /// <summary>The bar's full width in the header, in pixels.</summary>
    public const double BarWidth = 64;
    readonly UsageMeter _meter;
    readonly IUiTimer _tick;
    readonly TimeProvider _clock;
    readonly WorkTimer? _work;
    bool _reading;

    public UsageViewModel(DesktopSeams services, UsageMeter? meter = null, TimeProvider? clock = null, IUiTimers? timers = null)
    {
        _work = WorkTimer.FromConfig(services.Home);
        var instance = services.InstanceFolder;
        _clock = clock ?? TimeProvider.System;
        _meter = meter ?? UsageMeter.Shared;
        _meterChanged = () => Dispatcher.UIThread.Post(Refresh);
        _meter.Changed += _meterChanged;
        _meter.Attach(instance);
        TokenLedger.Shared.Attach(instance); // where each agent turn's tokens are filed, for the breakdown (WOR-0249)
        Breakdown = new TokenBreakdownViewModel(meter: _meter, clock: _clock);
        _tick = (timers ?? UiTimers.Real).Create(TimeSpan.FromSeconds(20), () => { Refresh(); ReadWork(); });
        _tick.Start();
        Refresh();
        ReadWork();
        TokenSaver.Load(instance);
        IdleClose.Load(instance);
        AgentCap.LoadInstance(instance); // the instance's most agents at work (WOR-0332)
        OptimiseTokens = TokenSaver.On; // before anyone listens: nothing to switch yet
    }

    readonly Action _meterChanged;

    /// <summary>What a click on the bar opens (WOR-0249): where the tokens went.</summary>
    public TokenBreakdownViewModel Breakdown { get; }

    /// <summary>The window has closed: the shared meter and the timer let go of this (WOR-0226).</summary>
    public void Stop()
    {
        _meter.Changed -= _meterChanged;
        _tick.Stop();
    }

    /// <summary>The Optimise tokens toggle beside the bar (WOR-0159, <see cref="TokenSaver"/>).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OptimiseTip))] [NotifyPropertyChangedFor(nameof(OptimiseLabel))] public partial bool OptimiseTokens { get; set; }
    /// <summary>Told when the toggle is flipped (the app switches agents and saves it).</summary>
    public Action<bool>? OptimiseChanged { get; set; }
    partial void OnOptimiseTokensChanged(bool value) => OptimiseChanged?.Invoke(value);
    /// <summary>The toggle's text says its state (WOR-0203), as well as the filled look when on.</summary>
    public string OptimiseLabel => OptimiseTokens ? "🍃 Optimise tokens: ON" : "🍃 Optimise tokens: off";
    public string OptimiseTip => (OptimiseTokens ? "On. " : "Off. ") + TokenSaver.Tip;

    /// <summary>"today 3h 12m": Claude time today; empty without claude-code-timer.</summary>
    [ObservableProperty] public partial string Today { get; set; } = "";
    [ObservableProperty] public partial string TodayTip { get; set; } = "";

    /// <summary>Today's Claude time, read off the UI thread (it looks at every recent timings file).</summary>
    void ReadWork()
    {
        if (_work is null || _reading) return;
        _reading = true;
        var now = _clock.GetLocalNow();
        Task.Run(() => _work.Today(now)).ContinueWith(t =>
        {
            Dispatcher.UIThread.Post(() =>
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
    /// <summary>"37%".</summary>
    [ObservableProperty] public partial string Percent { get; set; } = "";
    /// <summary>"2h 14m" until the 5-hour window resets; empty when unknown.</summary>
    [ObservableProperty] public partial string Timer { get; set; } = "";
    /// <summary>"wk 55%".</summary>
    [ObservableProperty] public partial string Week { get; set; } = "";
    /// <summary>80% or more of the 5-hour window, or the week, used, or out of usage until a reset: shown red.</summary>
    [ObservableProperty] public partial bool High { get; set; }
    /// <summary>The last reading is over an hour old, so it may be behind (only Darg's own agents report it).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Opacity))] public partial bool Stale { get; set; }
    /// <summary>A stale reading shows faded.</summary>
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
