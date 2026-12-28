using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    readonly MainViewModel _main;
    internal DesktopSeams Services => _main.Services;
    public IReadOnlyList<ThemeChoice> Themes { get; }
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

    [ObservableProperty] public partial string IdleMinutes { get; set; } = "";
    [ObservableProperty] public partial string IdleState { get; set; } = "";

    static string IdleWords() => IdleClose.Minutes <= 0
        ? "Off: idle agents keep their claude process until closed by hand."
        : $"An agent idle {IdleClose.Minutes} {(IdleClose.Minutes == 1 ? "minute" : "minutes")} has its claude process (and its MCP servers) closed. " +
          "It stays listed as resting and carries on with its conversation when sent a message. Never one mid-turn, one asking you something, " +
          "or one waiting on a background task.";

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

    public void IdleFromDisk()
    {
        IdleMinutes = IdleClose.Minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IdleState = IdleWords();
        MemoryFromDisk();
    }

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

    public void MemoryFromDisk()
    {
        MemoryPercent = MemoryCharge.HoldAbovePercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        MemoryState = MemoryCharge.Words(MemoryCharge.HoldAbovePercent);
        CapFromDisk();
    }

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

    public void CapFromDisk()
    {
        InstanceMax = AgentCap.InstanceMax.ToString(System.Globalization.CultureInfo.InvariantCulture);
        InstanceMaxState = AgentCap.InstanceWords(AgentCap.InstanceMax);
    }

    public System.Collections.ObjectModel.ObservableCollection<string> SyncAccounts { get; } = [];
    [ObservableProperty] public partial string? SyncAccount { get; set; }
    [ObservableProperty] public partial string SyncRepo { get; set; } = "";
    [ObservableProperty] public partial string SyncState { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConnect))] public partial bool SyncBusy { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanConnect))] public partial bool SyncConnected { get; set; }
    public bool CanConnect => !SyncBusy && !SyncConnected;

    void ShowSync()
    {
        var instance = InstanceConfig.Folder(Services.Environment, Services.Files);
        var now = SettingsRepo.Read(instance);
        SyncConnected = SettingsRepo.IsConnected(instance);
        SyncRepo = now?.Repo ?? SettingsRepo.DefaultName(instance);
        SyncAccount = now?.Account;
        if (now is not null) SyncAccounts.Add(now.Account);
        SyncState = SyncConnected ? Connected(now!) : "Not connected: settings stay on this machine.";
        if (SyncConnected) return;
        Task.Run(() => GitHub.Accounts(Services.Hub)).ContinueWith(t => _main.Ui.Post(() =>
        {
            if (t.IsFaulted) return;
            foreach (var a in t.Result.Where(a => !SyncAccounts.Contains(a))) SyncAccounts.Add(a);
            SyncAccount ??= SyncAccounts.FirstOrDefault();
        }), TaskScheduler.Default);
    }

    [RelayCommand] public async Task ConnectSync()
    {
        if (SyncBusy) return;
        SyncBusy = true;
        SyncState = "Connecting…";
        var (instance, account, repo) = (InstanceConfig.Folder(Services.Environment, Services.Files), SyncAccount, SyncRepo);
        try
        {
            var result = await Task.Run(() => SettingsRepo.Connect(instance, account, repo, GitRunner.Default.Git, Services.Hub, machine: Services.Machine));
            SyncConnected = SettingsRepo.IsConnected(instance);
            SyncState = result.Message;
            _connectSaid = SyncConnected ? result.Message : null;
            if (SyncConnected) _main.SettingsConnected();
        }
        finally { SyncBusy = false; }
    }

    string? _connectSaid;

    void SyncChanged()
    {
        if (!SyncConnected || SettingsRepo.Read(InstanceConfig.Folder(Services.Environment, Services.Files)) is not { } now) return;
        SyncState = Connected(now);
    }

    string Connected(SettingsRepo.Connection now)
    {
        var line = $"Connected to {now.Account}/{now.Repo}. ";
        var state = _main.SettingsSyncState;
        if (_main.SettingsSyncRunning) return line + "Syncing…";
        if (state is null) return line + (_connectSaid ?? "Not synced yet since Darg opened.");
        _connectSaid = null;
        return line + SyncWords(state, Services.Clock.GetLocalNow());
    }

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

    [ObservableProperty] public partial string PushTopic { get; set; } = "";
    [ObservableProperty] public partial string PushServer { get; set; } = PushConfig.DefaultServer;
    [ObservableProperty] public partial string PushState { get; set; } = "";

    void ShowPush() => _main.Ui.Post(() => PushState = _main.PushStatus());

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

    public void Refresh() => Mark();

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
