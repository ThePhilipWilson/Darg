using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>A project's consoles: tabs, each its own shell; the project's saved commands (dev servers,
/// test runs, a stack's "up") each open a tab running that command and leave the shell open after it.</summary>
public partial class ConsolesViewModel : ObservableObject
{
    public ObservableCollection<ConsoleTab> Tabs { get; } = [];
    public IReadOnlyList<CommandButton> Commands { get; }
    public bool HasCommands => Commands.Count > 0;
    [ObservableProperty] public partial ConsoleTab? Selected { get; set; }
    /// <summary>Raised to close a tab's process (the view owns the terminal controls).</summary>
    public event Action<ConsoleTab>? Closing;

    /// <summary>Every shell installed here, for the ▾ menu beside + Shell.</summary>
    public IReadOnlyList<ShellChoice> ShellChoices => _choices ??= _shells.Value.Select(sh => new ShellChoice(this, sh)).ToList();
    IReadOnlyList<ShellChoice>? _choices;

    /// <summary>What + Shell opens: the shell last picked from the menu (kept in instance.json, so every
    /// project and the next run open it too), else the platform's usual one.</summary>
    [ObservableProperty] public partial string DefaultShell { get; set; } = "";
    public string NewShellTip => DefaultShell.Length == 0 ? "Open a console" : $"Open a {DefaultShell} console (▾ for another shell)";

    readonly Lazy<IReadOnlyList<ShellInfo>> _shells;

    readonly IUiThread _ui;
    internal DesktopSeams Services { get; }

    /// <param name="shells">The shells installed here, found once for the whole app (WSL's distro list takes a moment to ask for).</param>
    public ConsolesViewModel(ProjectConfig project, Lazy<IReadOnlyList<ShellInfo>> shells, DesktopSeams services, IUiThread? ui = null)
    {
        _ui = ui ?? UiThreads.Real;
        _shells = shells;
        _project = project;
        Services = services;
        SelectedRepo = RepoChoices.FirstOrDefault();
        // only this OS's commands and those for every OS: one written for the other machine's shell would fail here (PRO-0011)
        Commands = SavedCommand.Here(project.Commands).Select(c => new CommandButton(c)).ToList();
        // WSL's distro list is slow to ask for: have the shells ready before the section opens
        _ = Task.Run(() =>
        {
            var name = Shells.Pick(_shells.Value, SavedDefault()).Name;
            _ui.Post(() => { if (DefaultShell.Length == 0) DefaultShell = name; });
        });
    }

    readonly ProjectConfig _project;

    partial void OnDefaultShellChanged(string value) => OnPropertyChanged(nameof(NewShellTip));

    /// <summary>The first time the section opens, there's a shell waiting, and Claude's sign-in is looked at.</summary>
    public void EnsureOne()
    {
        if (Tabs.Count == 0) NewShell();
        if (!_authAsked) RefreshAuth();
    }

    // Claude's sign-in (WOR-0456): `claude auth status` read when the section first opens, Sign in runs `claude auth login`
    // (which opens the browser itself) with no console, and the account and plan show once it's done
    bool _authAsked;
    /// <summary>What starts claude for the sign-in check (WOR-0492); null: the real one. Set by <see cref="MainViewModel.AgentLauncher"/>.</summary>
    public IAgentLauncher? Launcher { get; set; }
    [ObservableProperty] public partial string AuthText { get; set; } = "";
    /// <summary>Claude is known to be signed out: the Sign in button shows.</summary>
    [ObservableProperty] public partial bool CanSignIn { get; set; }
    [ObservableProperty] public partial bool SigningIn { get; set; }
    public bool ShowAuth => AuthText.Length > 0;
    partial void OnAuthTextChanged(string value) => OnPropertyChanged(nameof(ShowAuth));

    /// <summary>Ask claude who it is signed in as, off the UI thread.</summary>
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

    /// <summary>Raised with the answer once a sign-in ends (the tests' way to wait).</summary>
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
        try { return InstanceConfig.Load(folder: Services.InstanceFolder).Shell; } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    void OpenShell(ShellInfo sh)
    {
        DefaultShell = sh.Name;
        var folder = SelectedRepo?.Path ?? _project.WorkingFolder(home: Services.Home);
        // in a project with several repos the tab says which one it's in
        var name = HasRepoChoice && SelectedRepo is { } r ? $"{sh.Name} · {r.Name}" : sh.Name;
        Open(new ConsoleTab(this, name, folder, sh.Path, sh.Args));
    }

    /// <summary>The project's repos, for the picker beside + Shell (shown when there's more than one).</summary>
    public IReadOnlyList<RepoChoice> RepoChoices => _repoChoices ??= _project.ExistingRepos().Select(r => new RepoChoice(r)).ToList();
    IReadOnlyList<RepoChoice>? _repoChoices;
    public bool HasRepoChoice => RepoChoices.Count > 1;
    /// <summary>Where + Shell and the ▾ shells open; the first repo until another is picked.</summary>
    [ObservableProperty] public partial RepoChoice? SelectedRepo { get; set; }

    /// <summary>A shell picked from the menu opens and becomes what + Shell opens from now on.</summary>
    internal void Pick(ShellInfo sh)
    {
        OpenShell(sh);
        try
        {
            var config = InstanceConfig.Load(folder: Services.InstanceFolder);
            if (config.Shell == sh.Name) return;
            config.Shell = sh.Name;
            config.Save(folder: Services.InstanceFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { } // still opened; just not remembered
    }

    public void Run(SavedCommand c)
    {
        var cwd = c.Cwd is { Length: > 0 } d ? (Path.IsPathRooted(d) ? d : Path.Combine(_project.WorkingFolder(home: Services.Home), d)) : _project.WorkingFolder(home: Services.Home);
        // saved commands always run in the platform's usual shell (PowerShell on Windows), the one they were
        // written for, whatever + Shell opens; the shell stays open afterwards, so the output can be read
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

    /// <summary>A line that is only a shell's prompt with nothing typed after it (PowerShell "PS D:\x>", cmd "C:\x>",
    /// bash "me@host:~$"): the empty prompt that comes back after a command, which says nothing about its output.</summary>
    public static bool IsBarePrompt(string line) => BarePrompt.IsMatch(line);
    static readonly System.Text.RegularExpressions.Regex BarePrompt = new(
        @"^\s*(PS [^>]*>|[A-Za-z]:\\[^>]*>|[\w.-]+@[\w.-]+[^$#%>]*[$#%])\s*$");

    /// <summary>What a console shows now (the Darg API's terminal command): the last <paramref name="lines"/> lines of
    /// the tab named <paramref name="tab"/> (a name, or its 1-based number), else the selected one.</summary>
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
    /// <summary>Set by the view that draws this console: the last n non-empty-tailed lines of its screen and scrollback.</summary>
    public Func<int, string>? Reader { get; set; }
    public string ReadLast(int lines) => Reader?.Invoke(lines) ?? "";
    IRelayCommand? _close;
    public IRelayCommand CloseCommand => _close ??= new RelayCommand(Close);
    internal ConsolesViewModel Owner { get; } = owner;
    public void Close() => Owner.Close(this);
}
