using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    public static int SettingsQuietMs = 300;

    [ObservableProperty] public partial string SettingsNote { get; set; } = "";

    partial void OnSettingsNoteChanged(string value) => OnPropertyChanged(nameof(FooterLine));

    public int SettingsReloads { get; private set; }

    readonly Dictionary<string, SettingsWatch> _settingsWatch = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _settingsHeld = new(StringComparer.OrdinalIgnoreCase);

    sealed class SettingsWatch(string id, string path, IFileStore files) : IDisposable
    {
        public string Id { get; } = id;
        public string Path { get; } = path;
        public string? Seen { get; set; } = ReadText(files, path);
        public IFileWatcher? Watcher { get; set; }
        public IUiTimer? Quiet { get; set; }
        public void Dispose()
        {
            Watcher?.Dispose();
            Watcher = null;
            Quiet?.Stop();
            Quiet = null;
        }
    }

    readonly IFileWatch _files = DiskFileWatch.Instance;

    void Unwatch(string id)
    {
        if (_settingsWatch.Remove(id, out var gone)) gone.Dispose();
    }

    void WatchSettings()
    {
        var want = Projects.Select(p => (p.Config.Id, Path: ProjectData.SettingsFile(p.Config))).Where(x => x.Path is not null).ToList();
        foreach (var (id, w) in _settingsWatch.ToList())
            if (w.Watcher is null || !want.Any(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Path, w.Path, StringComparison.OrdinalIgnoreCase)))
                Unwatch(id);
        foreach (var (id, path) in want)
        {
            if (_settingsWatch.ContainsKey(id)) continue;
            var w = new SettingsWatch(id, path!, Files);
            _settingsWatch[id] = w;
            var folder = System.IO.Path.GetDirectoryName(path)!;
            if (!Files.DirectoryExists(folder)) continue;
            try
            {
                var watcher = _files.Watch(folder);
                watcher.Changed += e => { if (IsSettingsFile(e.Path) || (e.OldPath is not null && IsSettingsFile(e.OldPath))) Ui.Post(() => Later(w)); };
                watcher.Lost += () => Ui.Post(() => Later(w));
                w.Watcher = watcher;
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        }
    }

    static bool IsSettingsFile(string path) => string.Equals(Path.GetFileName(path), ProjectFile.FileName, StringComparison.OrdinalIgnoreCase);

    void StopWatchingSettings()
    {
        foreach (var w in _settingsWatch.Values) w.Dispose();
        _settingsWatch.Clear();
    }

    void Later(SettingsWatch w)
    {
        if (w.Watcher is null) return;
        w.Quiet ??= Services.Timers.Create(TimeSpan.FromMilliseconds(SettingsQuietMs), async () =>
        {
            w.Quiet!.Stop();
            var text = await Task.Run(() => ReadText(Files, w.Path));
            SettingsChanged(w, text);
        });
        w.Quiet.Stop();
        w.Quiet.Start();
    }

    static string? ReadText(IFileStore files, string path)
    {
        for (var i = 0; ; i++)
            try { return files.Exists(path) ? files.ReadAllText(path) : null; }
            catch (IOException) when (i < 5) { Thread.Sleep(50); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    void SettingsChanged(SettingsWatch w, string? text)
    {
        if (!_settingsWatch.TryGetValue(w.Id, out var now) || now != w) return;
        if (text == w.Seen) { ProjectFile.TakeWritten(w.Path, text); return; }
        if (ProjectFile.TakeWritten(w.Path, text)) { w.Seen = text; return; }
        if (Projects.FirstOrDefault(p => string.Equals(p.Config.Id, w.Id, StringComparison.OrdinalIgnoreCase)) is not { } vm) return;
        if (ProjectFileWatch.Changed(vm.Config, w.Seen, text) is not { } change) { w.Seen = text; return; }
        if (change.Error is not null)
        {
            SettingsNote = $"{vm.Name}'s {change.Error}; its settings stay as they were.";
            return;
        }
        if (Setup is { } setup && setup.HasEditsTo(w.Id))
        {
            _settingsHeld.Add(w.Id);
            SettingsNote = $"{vm.Name}'s project.json changed ({change.What}), not taken in while Setup has unsaved changes to it: "
                + "Close Setup to take it in, or Save to keep yours.";
            return;
        }
        w.Seen = text;
        _settingsHeld.Remove(w.Id);
        var keep = new ProjectConfig { Id = w.Id, Repos = [.. vm.Config.Repos] };
        var instance = InstanceConfig.Folder(Services.Environment, Services.Files);
        _ = Task.Run(() => ProjectData.ReadSettings(keep, instance));
        var inPlace = SetupViewModel.SameButCap(vm.Config, change.Config);
        Swap(Projects.Select(p => p == vm ? change.Config : p.Config).ToList());
        Setup?.Reloaded(change.Config);
        SettingsReloads++;
        SettingsNote = inPlace
            ? $"{vm.Name}'s project.json changed ({change.What}): taken in, its agents carry on."
            : $"{vm.Name}'s project.json changed ({change.What}): reloaded {vm.Name}.";
    }

    partial void OnSetupChanged(SetupViewModel? value)
    {
        if (value is not null || _settingsHeld.Count == 0) return;
        SettingsNote = "";
        foreach (var id in _settingsHeld.ToList())
        {
            _settingsHeld.Remove(id);
            if (_settingsWatch.TryGetValue(id, out var w) && w.Watcher is not null) Later(w);
        }
    }
}
