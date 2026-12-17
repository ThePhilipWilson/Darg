using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The app's own settings (the header's ⚙ Settings): the theme (a pick shows at once and is saved to
/// settings.json in the instance's synced/ folder), how long an idle agent keeps its claude process (WOR-0291), phone notifications through ntfy (AND-0006, kept in synced/ntfy.json), and phone access (<see cref="PhoneViewModel"/>, AND-0002).</summary>
public partial class SettingsViewModel : ObservableObject
{
    readonly MainViewModel _main;
    internal DesktopSeams Services => _main.Services;
    public IReadOnlyList<ThemeChoice> Themes { get; }
    /// <summary>Pairing a phone and the paired ones (AND-0002).</summary>
    public PhoneViewModel Phone { get; }
    [ObservableProperty] public partial string? Status { get; set; }

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        Phone = new PhoneViewModel(main.Ui);
        Themes = [.. Core.Platform.Themes.All.Select(t => new ThemeChoice(t, new RelayCommand(() => Pick(t))))];
        Mark();
        PushTopic = main.PushConfig?.Topic ?? "";
        PushServer = main.PushConfig?.Server ?? PushConfig.DefaultServer;
        main.PushChanged += ShowPush;
        ShowPush();
        ShowSync();
        main.SettingsSyncChanged += SyncChanged;
        IdleMinutes = IdleClose.Minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IdleState = IdleWords();
        MemoryFromDisk();
    }

    /// <summary>The Idle agents part (WOR-0291): minutes an agent may sit idle before its claude process is closed (0: never).</summary>
    [ObservableProperty] public partial string IdleMinutes { get; set; } = "";
    /// <summary>What the idle limit is now, or why what was typed wasn't taken.</summary>
    [ObservableProperty] public partial string IdleState { get; set; } = "";

    static string IdleWords() => IdleClose.Minutes <= 0
        ? "Off: idle agents keep their claude process until closed by hand."
        : $"An agent idle {IdleClose.Minutes} {(IdleClose.Minutes == 1 ? "minute" : "minutes")} has its claude process (and its MCP servers) closed. " +
          "It stays listed as resting and carries on with its conversation when sent a message. Never one mid-turn, one asking you something, " +
          "or one waiting on a background task.";

    /// <summary>Save the typed minutes; every agent idle now takes them at once.</summary>
    [RelayCommand] void SaveIdle()
    {
        if (IdleClose.Parse(IdleMinutes) is not { } minutes || minutes < 0 || minutes > IdleClose.MaxMinutes)
        {
            IdleState = $"\"{IdleMinutes}\" isn't a number of minutes from 0 (never) to {IdleClose.MaxMinutes}.";
            return;
        }
        var why = _main.SetIdleClose(minutes);
        IdleMinutes = IdleClose.Minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IdleState = IdleWords() + (why is null ? "" : $" Couldn't save it: {why}");
    }

    /// <summary>The idle limit changed in <c>synced/settings.json</c> (PER-0007, another machine's) or through the API: show it.</summary>
    public void IdleFromDisk()
    {
        IdleMinutes = IdleClose.Minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IdleState = IdleWords();
        MemoryFromDisk();
    }

    /// <summary>The Memory part (WOR-0294): the commit charge in percent above which new agents wait (0: never).</summary>
    [ObservableProperty] public partial string MemoryPercent { get; set; } = "";
    [ObservableProperty] public partial string MemoryState { get; set; } = "";

    [RelayCommand] void SaveMemory()
    {
        if (!int.TryParse(MemoryPercent?.Trim().TrimEnd('%'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var percent) || percent > 100)
        {
            MemoryState = $"'{MemoryPercent}' isn't a percentage from 0 (never) to 100.";
            return;
        }
        var why = _main.SetMemoryHold(percent);
        MemoryFromDisk();
        if (why is not null) MemoryState += $" Couldn't save it: {why}";
    }

    /// <summary>The threshold changed in <c>synced/settings.json</c>: show it.</summary>
    public void MemoryFromDisk()
    {
        MemoryPercent = MemoryCharge.HoldAbovePercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        MemoryState = MemoryCharge.Words(MemoryCharge.HoldAbovePercent);
        CapFromDisk();
    }

    /// <summary>The Agents at once part (WOR-0332): the most agents at work across every project (0: no limit).</summary>
    [ObservableProperty] public partial string InstanceMax { get; set; } = "";
    [ObservableProperty] public partial string InstanceMaxState { get; set; } = "";

    [RelayCommand] void SaveInstanceMax()
    {
        if (!int.TryParse(InstanceMax?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var max))
        {
            InstanceMaxState = $"'{InstanceMax}' isn't a whole number of agents (0: no limit).";
            return;
        }
        var why = _main.SetInstanceMax(max);
        CapFromDisk();
        if (why is not null) InstanceMaxState += $" Couldn't save it: {why}";
    }

    /// <summary>The instance's cap changed in <c>synced/settings.json</c> or through the API: show it.</summary>
    public void CapFromDisk()
    {
        InstanceMax = AgentCap.InstanceMax.ToString(System.Globalization.CultureInfo.InvariantCulture);
        InstanceMaxState = AgentCap.InstanceWords(AgentCap.InstanceMax);
    }

    /// <summary>The Sync part (PER-0008): the gh account and repo name the settings repo is under, and Connect.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> SyncAccounts { get; } = [];
    [ObservableProperty] public partial string? SyncAccount { get; set; }
    [ObservableProperty] public partial string SyncRepo { get; set; } = "";
    [ObservableProperty] public partial string SyncState { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConnect))] public partial bool SyncBusy { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConnect))] public partial bool SyncConnected { get; set; }
    public bool CanConnect => !SyncBusy && !SyncConnected;

    void ShowSync()
    {
        var instance = InstanceConfig.Folder(env: Services.Environment);
        var now = SettingsRepo.Read(instance);
        SyncConnected = SettingsRepo.IsConnected(instance);
        SyncRepo = now?.Repo ?? SettingsRepo.DefaultName(instance);
        SyncAccount = now?.Account;
        if (now is not null) SyncAccounts.Add(now.Account);
        SyncState = SyncConnected ? Connected(now!) : "Not connected: settings stay on this machine.";
        if (SyncConnected) return;
        // the accounts gh knows, read off the UI thread (gh auth status)
        Task.Run(() => GitHub.Accounts(Services.Hub)).ContinueWith(t => _main.Ui.Post(() =>
        {
            if (t.IsFaulted) return;
            foreach (var a in t.Result.Where(a => !SyncAccounts.Contains(a))) SyncAccounts.Add(a);
            SyncAccount ??= SyncAccounts.FirstOrDefault();
        }), TaskScheduler.Default);
    }

    /// <summary>Connect the settings repo (<see cref="SettingsRepo.Connect"/>), off the UI thread; the answer is the state line.</summary>
    [RelayCommand] public async Task ConnectSync()
    {
        if (SyncBusy) return;
        SyncBusy = true;
        SyncState = "Connecting…";
        var (instance, account, repo) = (InstanceConfig.Folder(env: Services.Environment), SyncAccount, SyncRepo);
        try
        {
            var result = await Task.Run(() => SettingsRepo.Connect(instance, account, repo, GitRunner.Default.Git, Services.Hub, machine: Services.Machine));
            SyncConnected = SettingsRepo.IsConnected(instance);
            SyncState = result.Message;
            _connectSaid = SyncConnected ? result.Message : null;
            if (SyncConnected) _main.SettingsConnected(); // kept synced from now on (PER-0009)
        }
        finally { SyncBusy = false; }
    }

    string? _connectSaid;

    /// <summary>A settings round started or ended (PER-0009): the line says how it stands.</summary>
    void SyncChanged()
    {
        if (!SyncConnected || SettingsRepo.Read(InstanceConfig.Folder(env: Services.Environment)) is not { } now) return;
        SyncState = Connected(now);
    }

    /// <summary>The connected line: the repo, then the last round as the footer says a project's (last synced, changes
    /// waiting to push, offline, can't push, a conflict), and what Connect said until a round has ended.</summary>
    string Connected(SettingsRepo.Connection now)
    {
        var line = $"Connected to {now.Account}/{now.Repo}. ";
        var state = _main.SettingsSyncState;
        if (_main.SettingsSyncRunning) return line + "Syncing…";
        if (state is null) return line + (_connectSaid ?? "Not synced yet since Darg opened.");
        _connectSaid = null;
        return line + SyncWords(state, Services.Clock.GetLocalNow());
    }

    /// <summary>A settings round's end in a sentence: "Synced 2 min ago.", "Offline · 1 change to push: it goes once the repo
    /// answers.", "1 conflict: …".</summary>
    public static string SyncWords(Core.Sync.SyncState state, DateTimeOffset now)
    {
        var words = SyncLineViewModel.Words(state, false, now);
        words = words.Length == 0 ? "" : char.ToUpperInvariant(words[0]) + words[1..];
        return state.Kind switch
        {
            Core.Sync.SyncKind.Offline or Core.Sync.SyncKind.ToPush => $"{words}: {(state.Ahead == 1 ? "it goes" : "they go")} once the repo answers.",
            Core.Sync.SyncKind.Conflict => $"{words}: the repo's version is in the file and this machine's beside it as a .mine copy.",
            _ => words + ".",
        };
    }

    /// <summary>The ntfy topic phone notifications go to (blank: off).</summary>
    [ObservableProperty] public partial string PushTopic { get; set; } = "";
    [ObservableProperty] public partial string PushServer { get; set; } = PushConfig.DefaultServer;
    /// <summary>How phone notifications stand: on or off, where to subscribe, the last answer and any problem.</summary>
    [ObservableProperty] public partial string PushState { get; set; } = "";

    void ShowPush() => _main.Ui.Post(() => PushState = _main.PushStatus());

    /// <summary>A fresh secret topic, saved and on at once.</summary>
    [RelayCommand] void NewPushTopic()
    {
        PushTopic = PushConfig.NewTopic();
        SavePush();
    }

    [RelayCommand] void SavePush()
    {
        var on = PushTopic.Trim().Length > 0;
        Status = _main.SavePush(on ? new PushConfig { Topic = PushTopic.Trim(), Server = PushServer.Trim(), Token = _main.PushConfig?.Token } : null);
    }

    [RelayCommand] void PushOff()
    {
        PushTopic = "";
        SavePush();
    }

    [RelayCommand] async Task PushTest() => PushState = await _main.PushTest() + Environment.NewLine + _main.PushStatus();

    void Pick(Theme theme)
    {
        Status = _main.SetTheme(theme);
        Mark();
    }

    /// <summary>The theme changed elsewhere (the API, or synced from another machine): tick the one now on.</summary>
    public void Refresh() => Mark();

    /// <summary>The phone notification settings changed in <c>synced/ntfy.json</c> (PER-0007, another machine's): show them.</summary>
    public void PushFromDisk()
    {
        PushTopic = _main.PushConfig?.Topic ?? "";
        PushServer = _main.PushConfig?.Server ?? PushConfig.DefaultServer;
    }

    void Mark()
    {
        foreach (var c in Themes) c.IsCurrent = c.Theme == ThemeManager.Current;
    }

    [RelayCommand] void Close()
    {
        _main.PushChanged -= ShowPush;
        _main.SettingsSyncChanged -= SyncChanged;
        _main.CloseSettings();
    }
}

/// <summary>A theme as a card to click: its name, a line on it, and a little picture of a window in its colours.</summary>
public partial class ThemeChoice(Theme theme, IRelayCommand pick) : ObservableObject
{
    public Theme Theme { get; } = theme;
    public IRelayCommand PickCommand { get; } = pick;
    public string Name => $"{Theme.Mark} {Theme.Name}";
    public string Blurb => Theme.Blurb;
    public string AutomationName => $"{Theme.Name} theme";
    [ObservableProperty] public partial bool IsCurrent { get; set; }

    IBrush B(string key) => new SolidColorBrush(Color.Parse(Theme.Colours[key]));
    public IBrush Bg => B("Bg");
    public IBrush Chrome => B("Chrome");
    public IBrush Panel => B("Panel");
    public IBrush Panel2 => B("Panel2");
    public IBrush Line => B("Line");
    public IBrush Ink => B("Ink");
    public IBrush Dim => B("Dim");
    public IBrush Accent => B("Accent");
    public IBrush OnAccent => B("OnAccent");
    public IBrush Ok => B("Ok");
    public IBrush Info => B("Info");
}
