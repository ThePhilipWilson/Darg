using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public static class RemoteHost
{
    static RemoteServer? _server;

    public static DargApi? Api { get; set; }
    public static bool Allowed { get; set; } = true;
    public static RemoteServer? Server => _server;
    public static string? Error { get; private set; }
    public static event Action? Changed;

    public static int? Port { get; set; }
    public static bool LoopbackOnly { get; set; }

    public static DesktopSeams? Services { get; set; }

    static int PortToUse() => Port ?? (int.TryParse(Services?.Environment.Variable("DARG_REMOTE_PORT"), out var p) ? p : RemoteAccess.PreferredPort);

    public static RemoteDevices Devices => _server?.Devices ?? new RemoteDevices(Services!.InstanceFolder, Services!.Files);

    public static RemoteServer? Ensure()
    {
        if (_server is not null) return _server;
        if (Api is null || !Allowed) return null;
        try
        {
            _server = RemoteServer.Start(Api, () => Services!.InstanceFolder, Services!.Environment, Services!.Files, port: PortToUse(), loopbackOnly: LoopbackOnly);
            _server.Pairing.Changed += () => Changed?.Invoke();
            _server.Paired += _ => Changed?.Invoke();
            Error = null;
        }
        catch (Exception e) { Error = e.Message; }
        Changed?.Invoke();
        return _server;
    }

    public static void StartIfPaired()
    {
        if (Allowed && Devices.All().Count > 0) Ensure();
    }

    public static void StopIfIdle()
    {
        if (_server is null || _server.Pairing.Code is not null || _server.Devices.All().Count > 0) return;
        _server.Dispose();
        _server = null;
        Changed?.Invoke();
    }

    public static IReadOnlyList<RemoteDevice> Revoke(string idOrName)
    {
        var gone = Devices.Revoke(idOrName);
        Changed?.Invoke();
        StopIfIdle();
        return gone;
    }

    public static string Shown(string code) => code.Length == 8 ? $"{code[..4]}-{code[4..]}" : code;
}

public partial class PhoneViewModel : ObservableObject
{
    readonly IUiTimer _tick;
    readonly IUiThread _ui;

    public ObservableCollection<PhoneDevice> Devices { get; } = [];
    [ObservableProperty] public partial string State { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Pairing))] public partial Geometry? Qr { get; set; }
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty] public partial string Countdown { get; set; } = "";
    [ObservableProperty] public partial string PairUri { get; set; } = "";
    public bool Pairing => Qr is not null;
    public bool Allowed => RemoteHost.Allowed;
    public bool NoDevices => Devices.Count == 0;

    public PhoneViewModel(IUiThread ui, IUiTimers? timers = null)
    {
        _ui = ui;
        _tick = (timers ?? UiTimers.Real).Create(TimeSpan.FromSeconds(1), Tick);
        RemoteHost.Changed += OnChanged;
        Refresh();
    }

    void OnChanged() => _ui.Post(Refresh);

    public void Detach()
    {
        RemoteHost.Changed -= OnChanged;
        _tick.Stop();
    }

    public void Refresh()
    {
        var server = RemoteHost.Server;
        State = !RemoteHost.Allowed ? "Phone access is turned off for this instance (\"remote\": false in instance.json)."
            : RemoteHost.Error is { } e ? $"Couldn't start: {e}"
            : server is null ? "Nothing listens until a phone is paired."
            : $"Listening on port {server.Port}, over TLS, at {string.Join(", ", RemoteAccess.Hosts().DefaultIfEmpty("no network address"))}. Off the home network, it's reachable over Tailscale once the PC and the phone are both on it.";
        ListSync(RemoteHost.Devices.All());
        if (server?.Pairing.Code is { } code)
        {
            if (Code != RemoteHost.Shown(code))
            {
                PairUri = server.PairUri() ?? "";
                Qr = Geometry.Parse(QrCode.Encode(PairUri).PathData(0));
                Code = RemoteHost.Shown(code);
            }
            _tick.Start();
            Tick();
        }
        else
        {
            Qr = null; Code = ""; PairUri = ""; Countdown = "";
            _tick.Stop();
        }
    }

    void Tick()
    {
        var server = RemoteHost.Server;
        if (server?.Pairing.Code is null) { if (Qr is not null) Refresh(); return; }
        var left = server.Pairing.Expires - server.Clock.GetLocalNow().DateTime;
        Countdown = $"Good for {(int)left.TotalMinutes}:{left.Seconds:D2}, once.";
    }

    void ListSync(IReadOnlyList<RemoteDevice> devices)
    {
        Devices.Clear();
        foreach (var d in devices.OrderBy(d => d.Paired)) Devices.Add(new PhoneDevice(d, new RelayCommand(() => RemoteHost.Revoke(d.Id))));
        OnPropertyChanged(nameof(NoDevices));
    }

    [RelayCommand]
    public void Pair()
    {
        if (RemoteHost.Ensure() is { } server) server.Pairing.Begin();
        Refresh();
    }

    [RelayCommand]
    void CancelPair()
    {
        RemoteHost.Server?.Pairing.Cancel();
        RemoteHost.StopIfIdle();
        Refresh();
    }
}

public sealed class PhoneDevice(RemoteDevice device, IRelayCommand revoke)
{
    public RemoteDevice Device { get; } = device;
    public string Name => Device.Name;
    public string Seen => $"paired {Device.Paired:d MMM yyyy}, " + (Device.LastSeen is { } s ? $"last seen {s:d MMM HH:mm}" : "not used yet");
    public IRelayCommand RevokeCommand { get; } = revoke;
    public string RevokeName => $"Revoke {Device.Name}";
}
