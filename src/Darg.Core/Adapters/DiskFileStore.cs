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
    public void MoveFolder(string from, string to) => Directory.Move(from, to);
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

    public byte[] ReadRange(string file, long offset, int count)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        stream.Seek(offset, SeekOrigin.Begin);
        count = (int)Math.Min(count, Math.Max(0, stream.Length - offset));
        var buffer = new byte[count];
        var read = 0;
        for (int n; read < count && (n = stream.Read(buffer, read, count - read)) > 0;) read += n;
        return read == count ? buffer : buffer[..read];
    }

    public void AppendBytes(string file, byte[] bytes)
    {
        using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read, 1, FileOptions.SequentialScan);
        stream.Write(bytes, 0, bytes.Length);
    }
    public DateTime LastWriteUtc(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : Directory.GetLastWriteTimeUtc(path);
    public DateTime FolderWriteUtc(string folder) => Directory.Exists(folder) ? Directory.GetLastWriteTimeUtc(folder) : DateTime.MinValue;

    public DateTime LatestWriteUtc(string folder)
    {
        if (!Directory.Exists(folder)) return DateTime.MinValue;
        var last = Directory.GetLastWriteTimeUtc(folder);
        try
        {
            foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                if (e.LastWriteTimeUtc > last) last = e.LastWriteTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return last;
    }

    public bool TryRenameFolder(string from, string to)
    {
        try { Directory.Move(from, to); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public bool IsLink(string folder)
    {
        try { return new DirectoryInfo(folder).LinkTarget is not null; } catch (Exception) { return true; }
    }

    public bool TryLink(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); return true; } catch (Exception) { return false; }
    }

    public bool ForceDeleteTree(string folder)
    {
        try
        {
            var info = new DirectoryInfo(folder);
            if (!info.Exists) return true;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { info.Delete(); return true; }
            foreach (var e in info.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                try
                {
                    if (e is DirectoryInfo d) { ForceDeleteTree(d.FullName); continue; }
                    if (e.Attributes.HasFlag(FileAttributes.ReadOnly)) e.Attributes &= ~FileAttributes.ReadOnly;
                    e.Delete();
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
            info.Delete();
            return true;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return !Directory.Exists(folder); }
    }

    public long TreeBytes(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        long bytes = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
        };
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", options)) bytes += f.Length;
        return bytes;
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
