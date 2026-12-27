using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class PreviewViewModel(PreviewConfig config, IShellOpen shell, IProcessStarter processes, IToolNetwork network, IEnvironment environment, IUiThread? ui = null, TimeProvider? clock = null) : ObservableObject, IDisposable
{
    readonly IUiThread _ui = ui ?? UiThreads.Real;
    readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public PreviewConfig Config { get; } = config;
    DevServer? _server;
    bool _opened;

    [ObservableProperty] public partial Uri? Page { get; set; }
    [ObservableProperty] public partial string Address { get; set; } = config.Url ?? "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ServerLabel))] public partial bool ServerRunning { get; set; }
    [ObservableProperty] public partial bool ShowLog { get; set; }
    [ObservableProperty] public partial string Log { get; set; } = "";
    public bool HasCommand => Config.Command is { Length: > 0 };
    public string ServerLabel => ServerRunning ? "■ Stop server" : "▶ Start server";
    public string ServerTip => $"{Config.Command}  (in {Config.Cwd})";

    public async Task Open()
    {
        if (_opened) return;
        _opened = true;
        if (Config.Url is { Length: > 0 } url && await Preview.Answers(url, network)) { Status = $"Already running at {url}"; Go(url); return; }
        if (HasCommand) StartServer();
        else Status = $"Nothing answers at {Config.Url}";
    }

    void StartServer()
    {
        _server?.Dispose();
        Log = "";
        Status = $"Starting: {Config.Command}";
        try { _server = new DevServer(processes, Config.Command!, Config.Cwd ?? environment.CurrentDirectory); }
        catch (Exception e) { Status = $"Couldn't start {Config.Command}: {e.Message}"; ShowLog = true; return; }
        var server = _server;
        ServerRunning = true;
        server.Line += _ => _ui.Post(() => { if (_server == server) Log = server.Log; });
        server.UrlFound += u => _ui.Post(async () => await ShowWhenUp(server, u));
        server.Exited += code => _ui.Post(() =>
        {
            if (_server != server) return;
            ServerRunning = false;
            Status = $"The server stopped (exit {code}).";
            ShowLog = code != 0 && code != -1;
        });
        if (Config.Url is { Length: > 0 } url)
            _ = Task.Run(async () =>
            {
                for (var i = 0; i < 60 && _server == server && server.Url is null; i++)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(1000), _clock);
                    if (server.Url is null && await Preview.Answers(url, network)) { _ui.Post(() => { if (server.Url is null) Go(url); }); return; }
                }
            });
    }

    async Task ShowWhenUp(DevServer server, string url)
    {
        for (var i = 0; i < 30 && _server == server && !await Preview.Answers(url, network); i++) await Task.Delay(TimeSpan.FromMilliseconds(500), _clock);
        if (_server != server) return;
        Status = $"Serving at {url}";
        Go(url);
    }

    void Go(string url)
    {
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) { Status = $"Not an address: {url}"; return; }
        Address = uri.ToString();
        Page = uri;
    }

    public void Navigated(Uri? uri) { if (uri is not null) Address = uri.ToString(); }

    [RelayCommand] void GoToAddress() => Go(Address.Trim());

    [RelayCommand]
    void ToggleServer()
    {
        if (ServerRunning) { var s = _server; _server = null; s?.Dispose(); ServerRunning = false; Status = "Server stopped."; }
        else if (HasCommand) StartServer();
    }

    [RelayCommand] void ToggleLog() => ShowLog = !ShowLog;

    [RelayCommand]
    void OpenInBrowser()
    {
        var url = Page?.ToString() ?? Address;
        if (url.Length > 0) shell.Open(url);
    }

    public void Close() => Dispose();
    public void Dispose() { _server?.Dispose(); _server = null; }
}
