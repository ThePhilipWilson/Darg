using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class ConsolesViewModel : ObservableObject
{
    public ObservableCollection<ConsoleTab> Tabs { get; } = [];
    public IReadOnlyList<CommandButton> Commands { get; }
    public bool HasCommands => Commands.Count > 0;
    [ObservableProperty] public partial ConsoleTab? Selected { get; set; }
    public event Action<ConsoleTab>? Closing;

    public IReadOnlyList<ShellChoice> ShellChoices => _choices ??= _shells.Value.Select(sh => new ShellChoice(this, sh)).ToList();
    IReadOnlyList<ShellChoice>? _choices;

    [ObservableProperty] public partial string DefaultShell { get; set; } = "";
    public string NewShellTip => DefaultShell.Length == 0 ? "Open a console" : $"Open a {DefaultShell} console (▾ for another shell)";

    readonly Lazy<IReadOnlyList<ShellInfo>> _shells;

    readonly IUiThread _ui;
    internal DesktopSeams Services { get; }

    public ConsolesViewModel(ProjectConfig project, Lazy<IReadOnlyList<ShellInfo>> shells, DesktopSeams services, IUiThread? ui = null)
    {
        _ui = ui ?? UiThreads.Real;
        _shells = shells;
        _project = project;
        Services = services;
        SelectedRepo = RepoChoices.FirstOrDefault();
        Commands = SavedCommand.Here(project.Commands).Select(c => new CommandButton(c)).ToList();
        _ = Task.Run(() =>
        {
            var name = Shells.Pick(_shells.Value, SavedDefault()).Name;
            _ui.Post(() => { if (DefaultShell.Length == 0) DefaultShell = name; });
        });
    }

    readonly ProjectConfig _project;

    partial void OnDefaultShellChanged(string value) => OnPropertyChanged(nameof(NewShellTip));

    public void EnsureOne()
    {
        if (Tabs.Count == 0) NewShell();
        if (!_authAsked) RefreshAuth();
    }

    bool _authAsked;
    public IAgentLauncher? Launcher { get; set; }
    [ObservableProperty] public partial string AuthText { get; set; } = "";
    [ObservableProperty] public partial bool CanSignIn { get; set; }
    [ObservableProperty] public partial bool SigningIn { get; set; }
    public bool ShowAuth => AuthText.Length > 0;
    partial void OnAuthTextChanged(string value) => OnPropertyChanged(nameof(ShowAuth));

    public Task RefreshAuth()
    {
        _authAsked = true;
        return Task.Run(() => ClaudeAuth.Check(null, Launcher)).ContinueWith(t => Show(t.Result), TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Show(ClaudeAuth a)
    {
        AuthText = a.Text;
        CanSignIn = a.Known && !a.SignedIn;
    }

    public Task? SignInTask { get; private set; }

    [RelayCommand(CanExecute = nameof(CanPressSignIn))]
    void SignIn()
    {
        SigningIn = true;
        AuthText = "Finish signing in in the browser that opened…";
        SignInTask = Task.Run(() => ClaudeAuth.SignIn(null, Launcher)).ContinueWith(t =>
        {
            SigningIn = false;
            Show(t.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
    bool CanPressSignIn() => !SigningIn;
    partial void OnSigningInChanged(bool value) => SignInCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    void NewShell() => OpenShell(Shells.Pick(_shells.Value, SavedDefault()));

    string? SavedDefault()
    {
        try { return InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files).Shell; } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    void OpenShell(ShellInfo sh)
    {
        DefaultShell = sh.Name;
        var folder = SelectedRepo?.Path ?? _project.WorkingFolder(home: Services.Home, files: Services.Files);
        var name = HasRepoChoice && SelectedRepo is { } r ? $"{sh.Name} · {r.Name}" : sh.Name;
        Open(new ConsoleTab(this, name, folder, sh.Path, sh.Args));
    }

    public IReadOnlyList<RepoChoice> RepoChoices => _repoChoices ??= _project.ExistingRepos(Services.Files).Select(r => new RepoChoice(r)).ToList();
    IReadOnlyList<RepoChoice>? _repoChoices;
    public bool HasRepoChoice => RepoChoices.Count > 1;
    [ObservableProperty] public partial RepoChoice? SelectedRepo { get; set; }

    internal void Pick(ShellInfo sh)
    {
        OpenShell(sh);
        try
        {
            var config = InstanceConfig.Load(folder: Services.InstanceFolder, files: Services.Files);
            if (config.Shell == sh.Name) return;
            config.Shell = sh.Name;
            config.Save(folder: Services.InstanceFolder, files: Services.Files);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
    }

    public void Run(SavedCommand c)
    {
        var cwd = c.Cwd is { Length: > 0 } d ? (Path.IsPathRooted(d) ? d : Path.Combine(_project.WorkingFolder(home: Services.Home, files: Services.Files), d)) : _project.WorkingFolder(home: Services.Home, files: Services.Files);
        var sh = _shells.Value[0];
        Open(new ConsoleTab(this, c.Name, cwd, sh.Path, sh.RunArgs(c.Command)));
    }

    void Open(ConsoleTab t)
    {
        Tabs.Add(t);
        Selected = t;
    }

    internal void Close(ConsoleTab t)
    {
        Closing?.Invoke(t);
        var i = Tabs.IndexOf(t);
        Tabs.Remove(t);
        if (Selected == t) Selected = Tabs.Count == 0 ? null : Tabs[Math.Min(i, Tabs.Count - 1)];
    }

    public sealed class CommandButton(SavedCommand c)
    {
        public string Name { get; } = c.Name;
        public string Tip { get; } = c.Command;
        public SavedCommand Command { get; } = c;
    }

    public sealed class ShellChoice(ConsolesViewModel owner, ShellInfo shell)
    {
        public string Name { get; } = shell.Name;
        public string Tip { get; } = shell.Path;
        IRelayCommand? _open;
        public IRelayCommand OpenCommand => _open ??= new RelayCommand(() => owner.Pick(shell));
    }

    public static bool IsBarePrompt(string line) => BarePrompt.IsMatch(line);
    static readonly System.Text.RegularExpressions.Regex BarePrompt = new(
        @"^\s*(PS [^>]*>|[A-Za-z]:\\[^>]*>|[\w.-]+@[\w.-]+[^$#%>]*[$#%])\s*$");

    public string Read(string? tab, int lines)
    {
        if (Tabs.Count == 0) throw new ApiError("The terminal has no console open.");
        ConsoleTab? t = tab is null ? Selected ?? Tabs[0]
            : Tabs.FirstOrDefault(x => x.Name.Equals(tab, StringComparison.OrdinalIgnoreCase))
              ?? (int.TryParse(tab, out var n) && n >= 1 && n <= Tabs.Count ? Tabs[n - 1] : null);
        if (t is null) throw new ApiError($"No console \"{tab}\". Open: {string.Join(", ", Tabs.Select(x => x.Name))}.");
        var text = t.ReadLast(Math.Clamp(lines, 1, 2000));
        return $"{t.Name}{(t.Ended ? " (ended)" : "")}:\n{text}";
    }

    [RelayCommand] void RunCommand(CommandButton? b) { if (b is not null) Run(b.Command); }
}

public sealed partial class ConsoleTab(ConsolesViewModel owner, string name, string cwd, string process, IReadOnlyList<string> args) : ObservableObject
{
    public string Name { get; } = name;
    public string Cwd { get; } = cwd;
    public string Process { get; } = process;
    public IReadOnlyList<string> Args { get; } = args;
    [ObservableProperty] public partial bool Ended { get; set; }
    public Func<int, string>? Reader { get; set; }
    public string ReadLast(int lines) => Reader?.Invoke(lines) ?? "";
    IRelayCommand? _close;
    public IRelayCommand CloseCommand => _close ??= new RelayCommand(Close);
    internal ConsolesViewModel Owner { get; } = owner;
    public void Close() => Owner.Close(this);
}
