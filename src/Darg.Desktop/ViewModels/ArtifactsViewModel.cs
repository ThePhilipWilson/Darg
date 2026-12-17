using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public static class ArtifactHost
{
    static ArtifactServer? _server;
    static bool _failed;

    public static ArtifactServer? Server => _server;

    public static void Start(string instanceFolder, IFileStore files)
    {
        if (_server is null && !_failed)
            try { _server = ArtifactServer.Start(instanceFolder, files); }
            catch (Exception) { _failed = true; }
    }

    public static event Action<string>? OpenRequested;
    public static void Open(string file) => OpenRequested?.Invoke(file);
}

public partial class ArtifactsViewModel : ObservableObject, IDisposable
{
    readonly Func<string, string?> _agentName;
    readonly IFileWatcher? _watch;
    readonly DispatcherTimer _debounce;
    readonly HashSet<string> _closed = new(StringComparer.OrdinalIgnoreCase);
    readonly BackgroundRead<List<Artifact>> _read;

    public IReadOnlyList<Artifact> All { get; private set; } = [];

    public string Folder { get; }
    public ObservableCollection<ArtifactGroup> Groups { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasOpen), nameof(Address), nameof(Owner))] public partial ArtifactEntry? Selected { get; set; }
    [ObservableProperty] public partial object? SelectedNode { get; set; }
    [ObservableProperty] public partial Uri? Page { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial Avalonia.Thickness WebInset { get; set; }
    public Avalonia.Controls.Control? WebHost { get; set; }
    public bool HasOpen => Selected is not null;
    public bool Empty => Groups.Count == 0;
    public string Address => Selected is null ? "" : Url(Selected.Artifact);
    public string Owner => Selected is null ? "" : _agentName(Selected.Artifact.Agent) is { } n ? $"sends go to {n}" : "its agent is gone: sends go nowhere";

    readonly IShellOpen _shell;
    readonly IUiThread _ui;

    public ArtifactsViewModel(string projectId, Func<string, string?> agentName, IShellOpen shell, DesktopSeams services, IFileWatch? watch = null, IUiThread? ui = null)
    {
        _ui = ui ?? UiThreads.Real;
        _agentName = agentName;
        Folder = ArtifactStore.Folder(projectId, services.InstanceFolder);
        _read = new(() => ArtifactStore.List(projectId, services.InstanceFolder, services.Files), Apply, e => Status = $"Couldn't read the artifacts: {e.Message}");
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); _ = Refresh(); });
        _ = Refresh();
        try
        {
            Directory.CreateDirectory(Folder);
            _watch = (watch ?? DiskFileWatch.Instance).Watch(Folder, subfolders: true);
            void Poke(FileChange e) { StallWatch.Shared.Count("Watch.Artifacts"); _ui.Post(() => { _debounce.Stop(); _debounce.Start(); }); }
            _watch.Changed += Poke;
        }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"ArtifactsViewModel: {swallowed.Message}"); }
    }

    public Task Refresh() => _read.Run();

    public void Dispose() { _watch?.Dispose(); _debounce.Stop(); _read.Dispose(); }

    void Apply(List<Artifact> all)
    {
        using var timing = StallWatch.Shared.Section("Artifacts.Refresh");
        var keep = Selected?.Artifact.Path;
        All = all;
        Groups.Clear();
        foreach (var g in all.GroupBy(a => a.Agent))
        {
            var group = new ArtifactGroup(g.Key, _agentName(g.Key) ?? "an agent no longer listed", !_closed.Contains(g.Key), this);
            foreach (var a in g) group.Children.Add(new ArtifactEntry(a));
            Groups.Add(group);
        }
        OnPropertyChanged(nameof(Empty));
        var again = Groups.SelectMany(g => g.Children).FirstOrDefault(e => string.Equals(e.Artifact.Path, keep, StringComparison.OrdinalIgnoreCase));
        if (again is not null) { Selected = again; SelectedNode = again; }
        Status = all.Count == 0 ? "No artifacts yet. Agents write them here when they have something to show." : $"{all.Count} {(all.Count == 1 ? "artifact" : "artifacts")} in {Folder}";
    }

    internal void Expanded(string agent, bool open) { if (open) _closed.Remove(agent); else _closed.Add(agent); }

    partial void OnSelectedNodeChanged(object? value)
    {
        if (value is ArtifactEntry e && e != Selected) Selected = e;
    }

    partial void OnSelectedChanged(ArtifactEntry? value) => Page = value is null ? null : new Uri(Url(value.Artifact));

    public async Task<bool> Show(string file)
    {
        if (Select(file)) return true;
        await Refresh();
        return Select(file);
    }

    bool Select(string file)
    {
        var e = Groups.SelectMany(g => g.Children).FirstOrDefault(x => string.Equals(x.Artifact.Path, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase));
        if (e is null) return false;
        Groups.First(g => g.Children.Contains(e)).IsExpanded = true;
        Selected = e;
        SelectedNode = e;
        return true;
    }

    public void Tell(string text) => Status = text;

    static string Url(Artifact a) => ArtifactHost.Server?.Url(a) ?? new Uri(a.Path).AbsoluteUri;

    [RelayCommand]
    void Reload()
    {
        if (Selected is null) return;
        Page = new Uri(Url(Selected.Artifact) + $"?r={DateTime.Now.Ticks}");
    }

    [RelayCommand]
    void OpenInBrowser()
    {
        if (Selected is null) return;
        _shell.Open(Address);
    }

    [RelayCommand]
    void ShowFile()
    {
        if (Selected is null) return;
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{Selected.Artifact.Path}\"")?.Dispose(); } catch (Exception swallowed) when (swallowed is System.InvalidOperationException or System.ComponentModel.Win32Exception or System.NotSupportedException or System.IO.IOException) { }
    }
}

public sealed partial class ArtifactGroup(string agent, string name, bool expanded, ArtifactsViewModel owner) : ObservableObject
{
    public string Agent { get; } = agent;
    public string Name { get; } = name;
    public ObservableCollection<ArtifactEntry> Children { get; } = [];
    public int Count => Children.Count;
    [ObservableProperty] public partial bool IsExpanded { get; set; } = expanded;
    partial void OnIsExpandedChanged(bool value) => owner.Expanded(Agent, value);
}

public sealed class ArtifactEntry(Artifact artifact)
{
    public Artifact Artifact { get; } = artifact;
    public string Title => Artifact.Title;
    public string When => Artifact.Modified.Date == DateTime.Today ? Artifact.Modified.ToString("HH:mm", CultureInfo.InvariantCulture) : Artifact.Modified.ToString("d MMM", CultureInfo.CurrentCulture);
    public IEnumerable<ArtifactEntry> Children => [];
    public bool IsExpanded { get; set; }
}
