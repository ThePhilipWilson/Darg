using System.Text;

namespace Darg.Core.Platform.Adapters;

public sealed class DiskFileStore : IFileStore
{
    public static readonly DiskFileStore Instance = new();

    public bool Exists(string file) => File.Exists(file);
    public bool DirectoryExists(string folder) => Directory.Exists(folder);
    public string ReadAllText(string file) => File.ReadAllText(file);
    public string[] ReadAllLines(string file) => File.ReadAllLines(file);
    public byte[] ReadAllBytes(string file) => File.ReadAllBytes(file);
    public DateTime LastWriteTime(string file) => File.GetLastWriteTime(file);

    public void WriteAllBytes(string file, byte[] bytes)
    {
        MakeFolderOf(file);
        File.WriteAllBytes(file, bytes);
    }

    public void WriteAllText(string file, string text)
    {
        MakeFolderOf(file);
        File.WriteAllText(file, text, new UTF8Encoding(false));
    }

    public void AppendAllText(string file, string text)
    {
        MakeFolderOf(file);
        File.AppendAllText(file, text);
    }

    public void WriteAllLines(string file, IEnumerable<string> lines)
    {
        MakeFolderOf(file);
        File.WriteAllLines(file, lines, new UTF8Encoding(false));
    }

    public bool TryCreateNew(string file, string text)
    {
        MakeFolderOf(file);
        try
        {
            using var s = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var w = new StreamWriter(s);
            w.Write(text);
            return true;
        }
        catch (IOException) when (File.Exists(file)) { return false; }
    }

    public string ReadAllTextShared(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public void CreateDirectory(string folder) => Directory.CreateDirectory(folder);

    public IReadOnlyList<string> Files(string folder, string pattern = "*", bool recursive = false) =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive })
            : [];

    public IReadOnlyList<string> Folders(string folder) => Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];

    public void Delete(string file) => File.Delete(file);
    public void DeleteFolder(string folder) => Directory.Delete(folder);
    public void DeleteTree(string folder) => Directory.Delete(folder, recursive: true);
    public bool IsEmpty(string folder) => Directory.GetFileSystemEntries(folder).Length == 0;
    public void Move(string from, string to, bool overwrite) => File.Move(from, to, overwrite);
    public void Copy(string from, string to) => File.Copy(from, to);
    public void Copy(string from, string to, bool overwrite) { MakeFolderOf(to); File.Copy(from, to, overwrite); }

    public IDisposable? TryLock(string file)
    {
        try
        {
            MakeFolderOf(file);
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public bool IsHeld(string file)
    {
        if (!File.Exists(file)) return false;
        try { using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }
    public DateTime CreatedUtc(string path) => Directory.Exists(path) ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path);

    public (long Length, long WriteTicks) Stamp(string file)
    {
        var info = new FileInfo(file);
        return (info.Length, info.LastWriteTimeUtc.Ticks);
    }

    static void MakeFolderOf(string file)
    {
        if (Path.GetDirectoryName(file) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
    }
}
