namespace Darg.Core.Platform;

public interface IFileStore
{
    bool Exists(string file);
    bool DirectoryExists(string folder);
    string ReadAllText(string file);
    string[] ReadAllLines(string file);
    byte[] ReadAllBytes(string file);
    void WriteAllBytes(string file, byte[] bytes);
    DateTime LastWriteTime(string file);
    void WriteAllText(string file, string text);
    void AppendAllText(string file, string text);
    void WriteAllLines(string file, IEnumerable<string> lines);
    void CreateDirectory(string folder);
    IReadOnlyList<string> Files(string folder, string pattern = "*", bool recursive = false);
    IReadOnlyList<string> Folders(string folder);
    void Delete(string file);
    void DeleteFolder(string folder);
    void DeleteTree(string folder);
    bool IsEmpty(string folder);
    void Move(string from, string to, bool overwrite);
    void MoveFolder(string from, string to);
    void Copy(string from, string to);
    void Copy(string from, string to, bool overwrite);
    IDisposable? TryLock(string file);
    bool IsHeld(string file);
    byte[] ReadRange(string file, long offset, int count);
    void AppendBytes(string file, byte[] bytes);
    DateTime CreatedUtc(string path);
    (long Length, long WriteTicks) Stamp(string file);
    bool TryCreateNew(string file, string text);
    string ReadAllTextShared(string file);
    DateTime LastWriteUtc(string path);
    DateTime FolderWriteUtc(string folder);
    DateTime LatestWriteUtc(string folder);
    bool TryRenameFolder(string from, string to);
    bool ForceDeleteTree(string folder);
    long TreeBytes(string folder);
    bool IsLink(string folder);
    bool TryLink(string link, string target);
}
