using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>
/// A project's project.json changing under a running Darg (PRO-0010): a pull or a text editor changes it, and that one project
/// reloads at once through Apply's swap (<see cref="Swap"/>), the others left running; a change to its commit rules alone is
/// taken in place, so its own agents carry on too. Darg's own writes (<see cref="ProjectFile.TakeWritten"/>) reload nothing,
/// and while Setup holds unsaved edits to the project the change waits, said in the footer, until Setup closes.
/// </summary>
public partial class MainViewModel
{
    /// <summary>How long after the last change to the file it is read: a sync's merge or an editor's save can touch it twice.</summary>
    public static int SettingsQuietMs = 300;

    /// <summary>The footer's line about the last project.json taken in, or held (PRO-0010); cleared when another project is picked.</summary>
    [ObservableProperty] public partial string SettingsNote { get; set; } = "";

    partial void OnSettingsNoteChanged(string value) => OnPropertyChanged(nameof(FooterLine));

    /// <summary>How many times a project.json changed outside has been taken in (a reload or in place), for the tests.</summary>
    public int SettingsReloads { get; private set; }

    readonly Dictionary<string, SettingsWatch> _settingsWatch = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _settingsHeld = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One project's project.json, watched: the text its running project was read from (<see cref="Seen"/>), and a
    /// quiet timer, so a burst of changes is read once.</summary>
    sealed class SettingsWatch(string id, string path) : IDisposable
    {
        public string Id { get; } = id;
        public string Path { get; } = path;
        public string? Seen { get; set; } = ReadText(path);
        public FileSystemWatcher? Watcher { get; set; }
        /// <summary>On the UI thread, as AutoSync's quiet timer is: a System.Threading.Timer posting to the dispatcher from its
        /// own thread broke the headless tests' rendering after a project was rebuilt.</summary>
        public DispatcherTimer? Quiet { get; set; }
        public void Dispose()
        {
            if (Watcher is { } w) { w.EnableRaisingEvents = false; w.Dispose(); }
            Watcher = null;
            Quiet?.Stop();
            Quiet = null;
        }
    }

    /// <summary>A watch for every project with its first repo here; started for new projects, stopped for gone ones, kept for
    /// the rest (a rebuilt project's watch carries on, so what it saw stays the baseline). Run at start and after every swap.</summary>
    void WatchSettings()
    {
        var want = Projects.Select(p => (p.Config.Id, Path: ProjectData.SettingsFile(p.Config))).Where(x => x.Path is not null).ToList();
        foreach (var (id, w) in _settingsWatch.ToList())
            // one set up before its .darg existed is made again, so a folder Darg's first save made is watched from then on
            if (w.Watcher is null || !want.Any(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Path, w.Path, StringComparison.OrdinalIgnoreCase)))
            {
                w.Dispose();
                _settingsWatch.Remove(id);
            }
        foreach (var (id, path) in want)
        {
            if (_settingsWatch.ContainsKey(id)) continue;
            var w = new SettingsWatch(id, path!);
            _settingsWatch[id] = w;
            var folder = System.IO.Path.GetDirectoryName(path)!;
            if (!Directory.Exists(folder)) continue; // no .darg yet: Darg's first save makes it, and the next swap watches it
            try
            {
                var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler changed = (_, e) => { if (IsSettingsFile(e.FullPath)) Dispatcher.UIThread.Post(() => Later(w)); };
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Deleted += changed;
                // a write goes to a temp file then a rename (ProjectFile.Write, and git's checkout too)
                watcher.Renamed += (_, e) => { if (IsSettingsFile(e.FullPath) || IsSettingsFile(e.OldFullPath)) Dispatcher.UIThread.Post(() => Later(w)); };
                watcher.Error += (_, _) => Dispatcher.UIThread.Post(() => Later(w)); // events were lost: look anyway
                watcher.EnableRaisingEvents = true;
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

    /// <summary>Reads the file once changes to it stop (UI thread; the read itself off it), and looks at it there.</summary>
    void Later(SettingsWatch w)
    {
        if (w.Watcher is null) return; // stopped
        w.Quiet ??= new DispatcherTimer(TimeSpan.FromMilliseconds(SettingsQuietMs), DispatcherPriority.Background, async (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            var text = await Task.Run(() => ReadText(w.Path));
            SettingsChanged(w, text);
        });
        w.Quiet.Stop();
        w.Quiet.Start();
    }

    /// <summary>The file's text, null when it isn't there; tried a few times while another program holds it.</summary>
    static string? ReadText(string path)
    {
        for (var i = 0; ; i++)
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (IOException) when (i < 5) { Thread.Sleep(50); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The project's project.json now reads <paramref name="text"/>: nothing when it's what the project was read from
    /// or Darg wrote it; held, said in the footer, while Setup has unsaved edits to the project; else taken in, and said.</summary>
    void SettingsChanged(SettingsWatch w, string? text)
    {
        if (!_settingsWatch.TryGetValue(w.Id, out var now) || now != w) return; // the project left, or moved repo, meanwhile
        if (text == w.Seen) { ProjectFile.TakeWritten(w.Path, text); return; }
        if (ProjectFile.TakeWritten(w.Path, text)) { w.Seen = text; return; } // Darg's own write
        if (Projects.FirstOrDefault(p => string.Equals(p.Config.Id, w.Id, StringComparison.OrdinalIgnoreCase)) is not { } vm) return;
        if (ProjectFileWatch.Changed(vm.Config, w.Seen, text) is not { } change) { w.Seen = text; return; }
        if (change.Error is not null)
        {
            // the last good text stays the baseline, so the fix is told against it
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
        // PRO-0009's kept copy follows what this machine now runs with, as a read at start would make it
        var keep = new ProjectConfig { Id = w.Id, Repos = [.. vm.Config.Repos] };
        var instance = InstanceConfig.Folder();
        _ = Task.Run(() => ProjectData.ReadSettings(keep, instance));
        var inPlace = SetupViewModel.SameButCap(vm.Config, change.Config);
        Swap(Projects.Select(p => p == vm ? change.Config : p.Config).ToList());
        Setup?.Reloaded(change.Config);
        SettingsReloads++;
        SettingsNote = inPlace
            ? $"{vm.Name}'s project.json changed ({change.What}): taken in, its agents carry on."
            : $"{vm.Name}'s project.json changed ({change.What}): reloaded {vm.Name}.";
    }

    /// <summary>Setup closed (saved or not): a project.json change it held is looked at again. Saved, the file is Setup's own
    /// write and nothing reloads; closed without saving, the change is taken in.</summary>
    partial void OnSetupChanged(SetupViewModel? value)
    {
        if (value is not null || _settingsHeld.Count == 0) return;
        SettingsNote = ""; // the held line no longer holds; a reload says its own
        foreach (var id in _settingsHeld.ToList())
        {
            _settingsHeld.Remove(id);
            if (_settingsWatch.TryGetValue(id, out var w) && w.Watcher is not null) Later(w);
        }
    }
}
