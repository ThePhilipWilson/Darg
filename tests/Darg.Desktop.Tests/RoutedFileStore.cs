using Darg.Core;

namespace Darg.Desktop.Tests;

public sealed class RoutedFileStore(IFileStore real, IFileStore memory, Func<string, bool> inMemory) : IFileStore
{
    IFileStore For(string path) => inMemory(path) ? memory : real;

    public bool Exists(string file) => For(file).Exists(file);
    public bool DirectoryExists(string folder) => For(folder).DirectoryExists(folder);
    public string ReadAllText(string file) => For(file).ReadAllText(file);
    public string[] ReadAllLines(string file) => For(file).ReadAllLines(file);
    public byte[] ReadAllBytes(string file) => For(file).ReadAllBytes(file);
    public void WriteAllBytes(string file, byte[] bytes) => For(file).WriteAllBytes(file, bytes);
    public DateTime LastWriteTime(string file) => For(file).LastWriteTime(file);
    public void WriteAllText(string file, string text) => For(file).WriteAllText(file, text);
    public void AppendAllText(string file, string text) => For(file).AppendAllText(file, text);
    public void WriteAllLines(string file, IEnumerable<string> lines) => For(file).WriteAllLines(file, lines);
    public void CreateDirectory(string folder) => For(folder).CreateDirectory(folder);
    public IReadOnlyList<string> Files(string folder, string pattern = "*", bool recursive = false) => For(folder).Files(folder, pattern, recursive);
    public IReadOnlyList<string> Folders(string folder) => For(folder).Folders(folder);
    public void Delete(string file) => For(file).Delete(file);
    public void DeleteFolder(string folder) => For(folder).DeleteFolder(folder);
    public void DeleteTree(string folder) => For(folder).DeleteTree(folder);
    public bool IsEmpty(string folder) => For(folder).IsEmpty(folder);

    public void Move(string from, string to, bool overwrite)
    {
        if (For(from) == For(to)) { For(from).Move(from, to, overwrite); return; }
        For(to).WriteAllBytes(to, For(from).ReadAllBytes(from));
        For(from).Delete(from);
    }

    public void MoveFolder(string from, string to)
    {
        if (For(from) == For(to)) { For(from).MoveFolder(from, to); return; }
        foreach (var f in For(from).Files(from, "*", true)) Move(f, Path.Combine(to, Path.GetRelativePath(from, f)), true);
        For(from).DeleteTree(from);
    }

    public void Copy(string from, string to) => Copy(from, to, false);

    public void Copy(string from, string to, bool overwrite)
    {
        if (For(from) == For(to)) { For(from).Copy(from, to, overwrite); return; }
        if (!overwrite && For(to).Exists(to)) throw new IOException($"{to} exists");
        For(to).WriteAllBytes(to, For(from).ReadAllBytes(from));
    }

    public IDisposable? TryLock(string file) => For(file).TryLock(file);
    public bool IsHeld(string file) => For(file).IsHeld(file);
    public byte[] ReadRange(string file, long offset, int count) => For(file).ReadRange(file, offset, count);
    public void AppendBytes(string file, byte[] bytes) => For(file).AppendBytes(file, bytes);
    public DateTime CreatedUtc(string path) => For(path).CreatedUtc(path);
    public (long Length, long WriteTicks) Stamp(string file) => For(file).Stamp(file);
    public bool TryCreateNew(string file, string text) => For(file).TryCreateNew(file, text);
    public string ReadAllTextShared(string file) => For(file).ReadAllTextShared(file);
    public DateTime LastWriteUtc(string path) => For(path).LastWriteUtc(path);
    public DateTime FolderWriteUtc(string folder) => For(folder).FolderWriteUtc(folder);
    public DateTime LatestWriteUtc(string folder) => For(folder).LatestWriteUtc(folder);
    public bool TryRenameFolder(string from, string to) => For(from) == For(to) && For(from).TryRenameFolder(from, to);
    public bool ForceDeleteTree(string folder) => For(folder).ForceDeleteTree(folder);
    public long TreeBytes(string folder) => For(folder).TreeBytes(folder);
    public bool IsLink(string folder) => For(folder).IsLink(folder);
    public bool TryLink(string link, string target) => For(link).TryLink(link, target);
}
