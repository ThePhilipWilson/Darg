using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Agents;

public static class SessionCarry
{
    public const string FolderName = "session";

    public static string Projects(IEnvironment env) => Path.Combine(UserHome.ClaudeConfig(env), "projects");

    public static string SessionFolder(string agentFolder) => Path.Combine(agentFolder, FolderName);

    public static string Key(string folder) => KeyOf(RealPath(folder));

    public static string KeyOf(string path)
    {
        var sb = new StringBuilder(path.Length);
        foreach (var c in path) sb.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' ? c : '-');
        if (sb.Length <= MaxKey) return sb.ToString();
        int h = 0;
        foreach (var c in path) h = unchecked(h * 31 + c);
        return sb.ToString(0, MaxKey) + "-" + Base36(Math.Abs((long)h));
    }

    const int MaxKey = 200;

    static string Base36(long n)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (n == 0) return "0";
        var s = new StringBuilder();
        for (; n > 0; n /= 36) s.Insert(0, digits[(int)(n % 36)]);
        return s.ToString();
    }

    public static string ConversationFile(string projects, string cwd, string sessionId) =>
        Path.Combine(projects, Key(cwd), sessionId + ".jsonl");

    public enum Outcome
    {
        Nothing,
        Copied,
        Appended,
        KeptLocal,
        NoneSaved,
        Failed,
    }

    public static Outcome Keep(string projects, string cwd, string sessionId, string agentFolder)
    {
        try
        {
            var from = Find(projects, cwd, sessionId);
            if (from is null) return Outcome.Nothing;
            var folder = SessionFolder(agentFolder);
            var to = Path.Combine(folder, sessionId + ".jsonl");
            var source = new FileInfo(from);
            var target = new FileInfo(to);
            Outcome done = Outcome.Nothing;
            if (!target.Exists || target.Length != source.Length || target.LastWriteTimeUtc < source.LastWriteTimeUtc)
            {
                if (target.Exists && target.Length < source.Length && Append(from, to)) done = Outcome.Appended;
                else
                {
                    Copy(from, to);
                    done = Outcome.Copied;
                }
            }
            foreach (var old in Directory.EnumerateFiles(folder, "*.jsonl"))
                if (!string.Equals(Path.GetFileName(old), sessionId + ".jsonl", StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            return done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Outcome.Failed; }
    }

    public static Outcome Bring(string projects, string cwd, string sessionId, string agentFolder)
    {
        try
        {
            var saved = new FileInfo(Path.Combine(SessionFolder(agentFolder), sessionId + ".jsonl"));
            if (!saved.Exists) return Outcome.NoneSaved;
            var to = ConversationFile(projects, cwd, sessionId);
            var local = new FileInfo(to);
            if (local.Exists && local.Length >= saved.Length) return Outcome.KeptLocal;
            Copy(saved.FullName, to);
            return Outcome.Copied;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Outcome.Failed; }
    }

    public static IReadOnlyList<ModelTokens> CarriedTokens(string projects, string cwd, string sessionId) =>
        TokenTally.CostState(Find(projects, cwd, sessionId));

    static string? Find(string projects, string cwd, string sessionId)
    {
        var file = ConversationFile(projects, cwd, sessionId);
        if (File.Exists(file)) return file;
        if (!Directory.Exists(projects)) return null;
        foreach (var dir in Directory.EnumerateDirectories(projects))
        {
            var there = Path.Combine(dir, sessionId + ".jsonl");
            if (File.Exists(there)) return there;
        }
        return null;
    }

    static bool Append(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var target = new FileStream(to, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.SequentialScan);
        var kept = target.Length;
        if (source.Length <= kept) return false;
        var a = new byte[81920];
        var b = new byte[81920];
        for (long left = kept; left > 0;)
        {
            var n = (int)Math.Min(a.Length, left);
            source.ReadExactly(a, 0, n);
            target.ReadExactly(b, 0, n);
            if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) return false;
            left -= n;
        }
        using var tail = new MemoryStream();
        source.CopyTo(tail);
        target.Seek(0, SeekOrigin.End);
        target.Write(tail.GetBuffer(), 0, (int)tail.Length);
        target.Flush(flushToDisk: false);
        return true;
    }

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var tmp = to + ".copying";
        File.Copy(from, tmp, overwrite: true);
        File.Move(tmp, to, overwrite: true);
    }


    static readonly object Gate = new();
    static Task _chain = Task.CompletedTask;

    public static Task<Outcome> KeepLater(string projects, string cwd, string sessionId, string agentFolder, Func<bool> stillSaved) =>
        Then(() =>
        {
            if (!stillSaved()) return Outcome.Nothing;
            var done = Keep(projects, cwd, sessionId, agentFolder);
            if (!stillSaved()) Forget(agentFolder);
            return done;
        });

    public static Task<Outcome> BringLater(string projects, string cwd, string sessionId, string agentFolder) =>
        Then(() => Bring(projects, cwd, sessionId, agentFolder));

    static Task<Outcome> Then(Func<Outcome> copy)
    {
        lock (Gate)
        {
            var next = _chain.ContinueWith(_ =>
            {
                try { return copy(); }
                catch (Exception) { return Outcome.Failed; }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _chain = next;
            return next;
        }
    }

    static void Forget(string agentFolder)
    {
        try
        {
            var folder = SessionFolder(agentFolder);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            if (Directory.Exists(agentFolder) && !Directory.EnumerateFileSystemEntries(agentFolder).Any()) Directory.Delete(agentFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void Flush(TimeSpan? timeout = null)
    {
        Task chain;
        lock (Gate) chain = _chain;
        try { chain.Wait(timeout ?? TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
    }


    public static string RealPath(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsRealPath(full) ?? UpperDrive(full);
            return UnixRealPath(full) ?? full;
        }
        catch (Exception) { return OperatingSystem.IsWindows() ? UpperDrive(full) : full; }
    }

    static string UpperDrive(string path) =>
        path.Length >= 2 && path[1] == ':' ? char.ToUpperInvariant(path[0]) + path[1..] : path;

    static string? WindowsRealPath(string path)
    {
        const uint FILE_READ_ATTRIBUTES = 0x80, SHARE_ALL = 7, OPEN_EXISTING = 3, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        using var handle = CreateFileW(path, FILE_READ_ATTRIBUTES, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var buffer = new StringBuilder(1024);
        var n = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (n == 0 || n >= buffer.Capacity) return null;
        var s = buffer.ToString();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s[8..];
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    static string? UnixRealPath(string path)
    {
        var p = realpath(Encoding.UTF8.GetBytes(path + "\0"), IntPtr.Zero);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { free(p); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    [DllImport("libc", EntryPoint = "realpath")]
    static extern IntPtr realpath(byte[] path, IntPtr resolved);

    [DllImport("libc", EntryPoint = "free")]
    static extern void free(IntPtr p);
}
