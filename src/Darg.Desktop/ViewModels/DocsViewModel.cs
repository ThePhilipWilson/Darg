using System.Globalization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class DocsViewModel : ObservableObject, IDisposable
{
    readonly List<string> _all = [];
    readonly IFileWatcher? _watch;
    readonly IUiTimer _debounce;
    readonly TimeProvider _clock;

    public string Folder { get; }
    public ObservableCollection<DocEntry> Files { get; } = [];
    public ObservableCollection<DocNode> Tree { get; } = [];
    readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);
    [ObservableProperty] public partial DocNode? SelectedNode { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Searching), nameof(Browsing))] public partial string Find { get; set; } = "";
    public bool Searching => Find.Trim().Length > 0;
    public bool Browsing => !Searching;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DocFolder))] public partial DocEntry? Selected { get; set; }
    public string? DocFolder => Selected is null ? null : Path.GetDirectoryName(Path.GetFullPath(Path.Combine(Folder, Selected.Path)));
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Reading))] public partial bool Editing { get; set; }
    [ObservableProperty] public partial string EditText { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    public bool Reading => !Editing;

    readonly IShellOpen _shell;
    readonly IFileStore _fileStore;

    readonly IUiThread _ui;

    public DocsViewModel(string folder, IShellOpen shell, IFileStore fileStore, IFileWatch? watch = null, IUiThread? ui = null, IUiTimers? timers = null, TimeProvider? clock = null)
    {

        _ui = ui ?? UiThreads.Real;

        _shell = shell;
        _clock = clock ?? TimeProvider.System;
        _fileStore = fileStore;
        Folder = folder;
        _debounce = (timers ?? UiTimers.Real).Create(TimeSpan.FromMilliseconds(400), () => { _debounce!.Stop(); Refresh(); });
        Scan();
        try
        {
            _watch = (watch ?? DiskFileWatch.Instance).Watch(folder, "*.md", subfolders: true);
            void Poke(FileChange e) { StallWatch.Shared.Count("Watch.Docs"); _ui.Post(() => { _debounce.Stop(); _debounce.Start(); }); }
            _watch.Changed += Poke;
        }
        catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"DocsViewModel: {swallowed.Message}"); }
    }

    public void Dispose() { _watch?.Dispose(); _debounce.Stop(); }

    void Scan()
    {
        _all.Clear();
        if (_fileStore.DirectoryExists(Folder))
            _all.AddRange(_fileStore.Files(Folder, "*.md", recursive: true)
                .Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/'))
                .Where(f => !f.Split('/').Any(part => part.StartsWith('.')))
                .Order(StringComparer.OrdinalIgnoreCase));
        Filter();
        BuildTree();
        Status = _fileStore.DirectoryExists(Folder) ? $"{_all.Count} docs in {Folder}" : $"No folder at {Folder}";
    }

    void BuildTree()
    {
        Tree.Clear();
        foreach (var n in Children("")) Tree.Add(n);
        if (Selected is not null) Reveal(Selected.Path);
    }

    IEnumerable<DocNode> Children(string dir)
    {
        var prefix = dir.Length == 0 ? "" : dir + "/";
        var under = _all.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(f => f[prefix.Length..]).ToList();
        foreach (var sub in under.Where(r => r.Contains('/')).Select(r => r[..r.IndexOf('/')]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var path = prefix + sub;
            var count = under.Count(r => r.StartsWith(sub + "/", StringComparison.OrdinalIgnoreCase));
            yield return new DocNode(this, sub, path, isDir: true, count) { IsExpanded = _open.Contains(path) };
        }
        foreach (var file in under.Where(r => !r.Contains('/')))
            yield return new DocNode(this, System.IO.Path.GetFileNameWithoutExtension(file), prefix + file, isDir: false, 0);
    }

    internal IEnumerable<DocNode> ChildrenOf(DocNode folder) => Children(folder.Path);
    internal void Opened(DocNode folder, bool open) { if (open) _open.Add(folder.Path); else _open.Remove(folder.Path); }

    void Reveal(string path)
    {
        var parts = path.Split('/');
        IList<DocNode> level = Tree;
        for (var i = 0; i < parts.Length; i++)
        {
            var sofar = string.Join('/', parts.Take(i + 1));
            var node = level.FirstOrDefault(n => n.Path.Equals(sofar, StringComparison.OrdinalIgnoreCase));
            if (node is null) return;
            if (i == parts.Length - 1) { _revealing = true; SelectedNode = node; _revealing = false; return; }
            node.IsExpanded = true;
            level = node.Children;
        }
    }

    bool _revealing;

    partial void OnSelectedNodeChanged(DocNode? value)
    {
        if (_revealing || value is null || value.IsDir) return;
        if (Selected?.Path != value.Path) Selected = new DocEntry(value.Path);
    }

    void Refresh()
    {
        using var timing = Darg.Core.Platform.StallWatch.Shared.Section("Docs.Refresh");
        var keep = Selected?.Path;
        Scan();
        if (keep is not null && !Editing) Load(keep);
    }

    partial void OnFindChanged(string value)
    {
        Filter();
        if (!Searching && Selected is not null) Reveal(Selected.Path);
    }

    void Filter()
    {
        var words = Find.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var keep = Selected?.Path;
        Files.Clear();
        foreach (var f in _all.Where(f => words.All(w => f.Contains(w, StringComparison.OrdinalIgnoreCase))))
            Files.Add(new DocEntry(f));
        if (keep is not null) Selected = Files.FirstOrDefault(f => f.Path == keep) ?? Selected;
    }

    partial void OnSelectedChanged(DocEntry? value)
    {
        if (value is null) return;
        if (Editing) Editing = false;
        Load(value.Path);
    }

    void Load(string path)
    {
        try { Text = _fileStore.ReadAllText(Path.Combine(Folder, path)); }
        catch (Exception e) { Text = $"Couldn't read {path}: {e.Message}"; }
    }

    [RelayCommand]
    void Edit()
    {
        if (Selected is null) return;
        EditText = Text.Replace("\r\n", "\n");
        Editing = true;
    }

    [RelayCommand]
    void Save()
    {
        if (Selected is null || !Editing) return;
        var path = Path.Combine(Folder, Selected.Path);
        try
        {
            var crlf = _fileStore.Exists(path) && _fileStore.ReadAllText(path).Contains("\r\n");
            _fileStore.WriteAllText(path, crlf ? EditText.Replace("\n", "\r\n") : EditText);
            Text = EditText;
            Editing = false;
            Status = $"Saved {Selected.Path} at {_clock.GetLocalNow():HH:mm}";
        }
        catch (Exception e) { Status = $"Couldn't save: {e.Message}"; }
    }

    [RelayCommand] void Cancel() => Editing = false;

    public Func<string, bool>? OpenElsewhere { get; set; }

    public bool Show(string doc)
    {
        Find = "";
        var full = Path.GetFullPath(Path.Combine(Folder, doc));
        var rel = Path.GetRelativePath(Folder, full).Replace('\\', '/');
        var inside = rel != ".." && !rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
        if (inside && _all.FirstOrDefault(f => f.Equals(rel, StringComparison.OrdinalIgnoreCase)) is { } hit)
        {
            Selected = Files.FirstOrDefault(f => f.Path == hit);
            Reveal(hit);
            return true;
        }
        if (!_fileStore.Exists(full)) { Status = $"No doc at {full}"; return false; }
        var path = full.Replace('\\', '/');
        if (!path.Equals(Selected?.Path, StringComparison.OrdinalIgnoreCase)) Selected = new DocEntry(path);
        _revealing = true; SelectedNode = null; _revealing = false;
        Status = $"Outside the docs folder: {path}";
        return true;
    }

    public void OpenLink(string link)
    {
        switch (Core.Projects.DocLinks.Resolve(link, Selected?.Path, _all, Folder, _fileStore))
        {
            case Core.Projects.DocLink.Doc(var hit) when hit.Equals(Selected?.Path, StringComparison.OrdinalIgnoreCase):
                Status = "That link is to this doc.";
                break;
            case Core.Projects.DocLink.Doc(var hit):
                Show(hit);
                break;
            case Core.Projects.DocLink.Elsewhere(var full):
                if (OpenElsewhere?.Invoke(full) == true) break;
                Show(full);
                break;
            case Core.Projects.DocLink.External(var target):
                Status = _shell.Open(target) ? $"Opened {target}" : $"Couldn't open {target}";
                break;
            case Core.Projects.DocLink.Missing(var reason):
                Status = reason;
                break;
        }
    }
}

public sealed partial class DocNode : ObservableObject
{
    readonly DocsViewModel _docs;
    bool _filled;
    public string Name { get; }
    public string Path { get; }
    public bool IsDir { get; }
    public string Count { get; }
    public ObservableCollection<DocNode> Children { get; } = [];
    [ObservableProperty] public partial bool IsExpanded { get; set; }

    public DocNode(DocsViewModel docs, string name, string path, bool isDir, int count)
    {
        _docs = docs; Name = name; Path = path; IsDir = isDir; Count = isDir ? count.ToString(CultureInfo.InvariantCulture) : "";
        if (isDir) Children.Add(new DocNode(docs, "…", "", false, 0));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (!IsDir) return;
        _docs.Opened(this, value);
        if (!value || _filled) return;
        _filled = true;
        Children.Clear();
        foreach (var c in _docs.ChildrenOf(this)) Children.Add(c);
    }

    public override string ToString() => Path;
}

public sealed class DocEntry(string path)
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);
    public string Where { get; } = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
    public override string ToString() => Path;
}
