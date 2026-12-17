namespace Darg.Core.Platform;

public enum FileChangeKind { Created, Changed, Deleted, Renamed }

public readonly record struct FileChange(FileChangeKind Kind, string Path, string? OldPath = null);

public interface IFileWatcher : IDisposable
{
    event Action<FileChange>? Changed;
    event Action? Lost;
}

public interface IFileWatch
{
    IFileWatcher Watch(string folder, string filter = "*", bool subfolders = false);
}
