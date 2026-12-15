namespace Darg.Core.Platform;

/// <summary>
/// What the board, card, note, plan and report stores want from the filesystem (WOR-0499), in their own terms.
/// A store takes one as a required first parameter, handed down from the composition root (the one place that names <see cref="DiskFileStore.Instance"/>), so a
/// test passes a fake and needs no folder. Paths are as the caller names them; a missing file or folder is never an
/// exception from <see cref="Exists"/>, <see cref="DirectoryExists"/> or the listings (an empty list).
/// </summary>
public interface IFileStore
{
    bool Exists(string file);
    bool DirectoryExists(string folder);
    string ReadAllText(string file);
    string[] ReadAllLines(string file);
    byte[] ReadAllBytes(string file);
    /// <summary>Writes the bytes as they are, making the folder first when it isn't there (WOR-0497).</summary>
    void WriteAllBytes(string file, byte[] bytes);
    /// <summary>When a file was last written, in local time (WOR-0497).</summary>
    DateTime LastWriteTime(string file);
    /// <summary>Writes UTF-8 without a byte order mark, making the folder first when it isn't there.</summary>
    void WriteAllText(string file, string text);
    void WriteAllLines(string file, IEnumerable<string> lines);
    void CreateDirectory(string folder);
    /// <summary>The files directly in a folder (or below it) matching a pattern such as "*.md" ("*" for all).</summary>
    IReadOnlyList<string> Files(string folder, string pattern = "*", bool recursive = false);
    /// <summary>The folders directly in a folder.</summary>
    IReadOnlyList<string> Folders(string folder);
    void Delete(string file);
    /// <summary>Removes a folder that is empty (<see cref="IsEmpty"/>).</summary>
    void DeleteFolder(string folder);
    /// <summary>Whether a folder holds no file and no folder.</summary>
    bool IsEmpty(string folder);
    void Move(string from, string to, bool overwrite);
    void Copy(string from, string to);
    /// <summary>When a file or folder was made.</summary>
    DateTime CreatedUtc(string path);
    /// <summary>A file's size and last write time (ticks): what changed when either differs from the last look.</summary>
    (long Length, long WriteTicks) Stamp(string file);
}
