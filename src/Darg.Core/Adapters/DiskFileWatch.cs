using Darg.Core.Platform;

namespace Darg.Core.Platform.Adapters;

/// <summary>The real <see cref="IFileWatch"/>, on the OS's file system watcher: the only place one is made.</summary>
public sealed class DiskFileWatch : IFileWatch
{
    /// <summary>The one real watch the app's features use unless a test gives them another.</summary>
    public static readonly IFileWatch Instance = new DiskFileWatch();

    public IFileWatcher Watch(string folder, string filter = "*", bool subfolders = false) => new Watcher(folder, filter, subfolders);

    sealed class Watcher : IFileWatcher
    {
        readonly FileSystemWatcher _w;
        public event Action<FileChange>? Changed;
        public event Action? Lost;

        public Watcher(string folder, string filter, bool subfolders)
        {
            _w = new FileSystemWatcher(folder, filter)
            {
                IncludeSubdirectories = subfolders,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _w.Created += (_, e) => Changed?.Invoke(new(FileChangeKind.Created, e.FullPath));
            _w.Changed += (_, e) => Changed?.Invoke(new(FileChangeKind.Changed, e.FullPath));
            _w.Deleted += (_, e) => Changed?.Invoke(new(FileChangeKind.Deleted, e.FullPath));
            _w.Renamed += (_, e) => Changed?.Invoke(new(FileChangeKind.Renamed, e.FullPath, e.OldFullPath));
            _w.Error += (_, _) => Lost?.Invoke();
            try { _w.EnableRaisingEvents = true; }
            catch { _w.Dispose(); throw; }
        }

        public void Dispose() => _w.Dispose();
    }
}
