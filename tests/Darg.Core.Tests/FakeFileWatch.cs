using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>An <see cref="IFileWatch"/> that watches nothing on disk: a test raises each change by hand with
/// <see cref="Raise"/>, so it never waits for the OS to notice. Honours the folder, filter and subfolder rules of the real one.</summary>
public sealed class FakeFileWatch : IFileWatch
{
    readonly List<Watcher> _live = [];
    /// <summary>Folders <see cref="Watch"/> refuses, as the real one refuses a folder that isn't there.</summary>
    public HashSet<string> Unwatchable { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every watch started, disposed or not.</summary>
    public List<(string Folder, string Filter, bool Subfolders)> Started { get; } = [];
    public int Active { get { lock (_live) return _live.Count(w => !w.Disposed); } }

    public IFileWatcher Watch(string folder, string filter = "*", bool subfolders = false)
    {
        if (Unwatchable.Contains(folder)) throw new DirectoryNotFoundException(folder);
        var w = new Watcher(folder, filter, subfolders);
        lock (_live) _live.Add(w);
        Started.Add((folder, filter, subfolders));
        return w;
    }

    /// <summary>Report <paramref name="change"/> to every live watch it falls under.</summary>
    public void Raise(FileChangeKind kind, string path, string? oldPath = null)
    {
        Watcher[] all; lock (_live) all = _live.ToArray();
        foreach (var w in all) w.Offer(new FileChange(kind, path, oldPath));
    }

    /// <summary>Tell every live watch it lost track of changes.</summary>
    public void Lose()
    {
        Watcher[] all; lock (_live) all = _live.ToArray();
        foreach (var w in all) w.Lose();
    }

    sealed class Watcher(string folder, string filter, bool subfolders) : IFileWatcher
    {
        public bool Disposed { get; private set; }
        public event Action<FileChange>? Changed;
        public event Action? Lost;

        public void Offer(FileChange c)
        {
            if (Disposed || !Covers(c.Path)) return;
            Changed?.Invoke(c);
        }

        public void Lose() { if (!Disposed) Lost?.Invoke(); }

        bool Covers(string path)
        {
            var rel = Path.GetRelativePath(folder, path);
            if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return false;
            if (!subfolders && rel.Contains(Path.DirectorySeparatorChar)) return false;
            if (filter == "*" || filter == "*.*") return true;
            var name = Path.GetFileName(path);
            return filter.StartsWith("*.", StringComparison.Ordinal)
                ? name.EndsWith(filter[1..], StringComparison.OrdinalIgnoreCase)
                : name.Equals(filter, StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose() => Disposed = true;
    }
}
