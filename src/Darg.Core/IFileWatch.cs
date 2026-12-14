namespace Darg.Core.Platform;

/// <summary>What happened to a file or folder a watcher reports.</summary>
public enum FileChangeKind { Created, Changed, Deleted, Renamed }

/// <summary>One change: its kind and path (the new path of a rename, with <see cref="OldPath"/> the one it had).</summary>
public readonly record struct FileChange(FileChangeKind Kind, string Path, string? OldPath = null);

/// <summary>A running watch on a folder. Events come from a thread of the watcher's own (any thread, for a fake).</summary>
public interface IFileWatcher : IDisposable
{
    /// <summary>Something under the watched folder changed.</summary>
    event Action<FileChange>? Changed;
    /// <summary>The watcher lost track (its buffer overflowed or it failed): anything may have changed.</summary>
    event Action? Lost;
}

/// <summary>The one door for watching files: what a feature takes in place of reaching for the OS's watcher. The real
/// adapter is <c>DiskFileWatch</c>; tests use <c>FakeFileWatch</c>, which raises events by hand.</summary>
public interface IFileWatch
{
    /// <summary>Starts watching <paramref name="folder"/> for names matching <paramref name="filter"/> (a file name or a
    /// <c>*.ext</c> pattern, default all), with its subfolders when asked. Reports creations, deletions, renames and
    /// writes. Throws <see cref="IOException"/>, <see cref="ArgumentException"/> or <see cref="UnauthorizedAccessException"/>
    /// when the folder can't be watched (it isn't there, say), as the OS's watcher does.</summary>
    IFileWatcher Watch(string folder, string filter = "*", bool subfolders = false);
}
