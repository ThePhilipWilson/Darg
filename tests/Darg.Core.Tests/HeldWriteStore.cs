using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0580: a MemoryFileStore the writer thread and the test can both use (every call under one lock), which holds a
/// write to a named file (the first one only) until the test lets it go, and can refuse a folder delete a set number of times as a held file does.</summary>
public sealed class HeldWriteStore(MemoryFileStore? inner = null) : IFileStore
{
    readonly MemoryFileStore _m = inner ?? new();
    readonly object _gate = new();
    readonly Dictionary<string, Hold> _holds = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _refuse = new(StringComparer.OrdinalIgnoreCase);

    public sealed class Hold
    {
        public readonly ManualResetEventSlim Entered = new(), Released = new();
        public bool WaitEntered() => Entered.Wait(TimeSpan.FromMinutes(2));
        public void Release() => Released.Set();
    }

    static string Key(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    /// <summary>Holds the next write to this file (its .tmp too) until Release.</summary>
    public Hold HoldWrites(string file)
    {
        var h = new Hold();
        lock (_gate) _holds[Key(file)] = h;
        return h;
    }

    /// <summary>DeleteTree of this folder throws as a held file makes it, this many times.</summary>
    public void Refuse(string folder, int times) { lock (_gate) _refuse[Key(folder)] = times; }

    public bool HasFile(string file) { lock (_gate) return _m.Exists(file); }
    public MemoryFileStore Memory => _m;

    T With<T>(Func<T> f) { lock (_gate) return f(); }
    void With(Action f) { lock (_gate) f(); }

    void Held(string file)
    {
        Hold? h;
        var k = Key(file);
        var name = k.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? k[..^4] : k;
        lock (_gate) { _holds.TryGetValue(name, out h); _holds.Remove(name); }
        if (h is null) return;
        h.Entered.Set();
        h.Released.Wait(TimeSpan.FromMinutes(2));
    }

    public void WriteAllText(string file, string text) { Held(file); With(() => _m.WriteAllText(file, text)); }
    public void DeleteTree(string folder)
    {
        lock (_gate)
        {
            var k = Key(folder);
            if (_refuse.TryGetValue(k, out var n) && n > 0) { _refuse[k] = n - 1; throw new IOException("held: " + folder); }
            _m.DeleteTree(folder);
        }
    }

    public bool Exists(string file) => With(() => _m.Exists(file));
    public bool DirectoryExists(string folder) => With(() => _m.DirectoryExists(folder));
    public string ReadAllText(string file) => With(() => _m.ReadAllText(file));
    public string[] ReadAllLines(string file) => With(() => _m.ReadAllLines(file));
    public byte[] ReadAllBytes(string file) => With(() => _m.ReadAllBytes(file));
    public void WriteAllBytes(string file, byte[] bytes) => With(() => _m.WriteAllBytes(file, bytes));
    public DateTime LastWriteTime(string file) => With(() => _m.LastWriteTime(file));
    public void AppendAllText(string file, string text) => With(() => _m.AppendAllText(file, text));
    public void WriteAllLines(string file, IEnumerable<string> lines) => With(() => _m.WriteAllLines(file, lines));
    public void CreateDirectory(string folder) => With(() => _m.CreateDirectory(folder));
    public IReadOnlyList<string> Files(string folder, string pattern = "*", bool recursive = false) => With(() => _m.Files(folder, pattern, recursive));
    public IReadOnlyList<string> Folders(string folder) => With(() => _m.Folders(folder));
    public void Delete(string file) => With(() => _m.Delete(file));
    public void DeleteFolder(string folder) => With(() => _m.DeleteFolder(folder));
    public bool IsEmpty(string folder) => With(() => _m.IsEmpty(folder));
    public void Move(string from, string to, bool overwrite) => With(() => _m.Move(from, to, overwrite));
    public void MoveFolder(string from, string to) => With(() => _m.MoveFolder(from, to));
    public void Copy(string from, string to) => With(() => _m.Copy(from, to));
    public void Copy(string from, string to, bool overwrite) => With(() => _m.Copy(from, to, overwrite));
    public IDisposable? TryLock(string file) => With(() => _m.TryLock(file));
    public bool IsHeld(string file) => With(() => _m.IsHeld(file));
    public byte[] ReadRange(string file, long offset, int count) => With(() => _m.ReadRange(file, offset, count));
    public void AppendBytes(string file, byte[] bytes) => With(() => _m.AppendBytes(file, bytes));
    public DateTime CreatedUtc(string path) => With(() => _m.CreatedUtc(path));
    public (long Length, long WriteTicks) Stamp(string file) => With(() => _m.Stamp(file));
    public bool TryCreateNew(string file, string text) => With(() => _m.TryCreateNew(file, text));
    public string ReadAllTextShared(string file) => With(() => _m.ReadAllTextShared(file));
    public DateTime LastWriteUtc(string path) => With(() => _m.LastWriteUtc(path));
    public DateTime FolderWriteUtc(string folder) => With(() => _m.FolderWriteUtc(folder));
    public DateTime LatestWriteUtc(string folder) => With(() => _m.LatestWriteUtc(folder));
    public bool TryRenameFolder(string from, string to) => With(() => _m.TryRenameFolder(from, to));
    public bool ForceDeleteTree(string folder) => With(() => _m.ForceDeleteTree(folder));
    public long TreeBytes(string folder) => With(() => _m.TreeBytes(folder));
    public bool IsLink(string folder) => With(() => _m.IsLink(folder));
    public bool TryLink(string link, string target) => With(() => _m.TryLink(link, target));
}
