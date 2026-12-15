using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Agents;

/// <summary>An agent's Claude conversation travels with it (AGE-0005): Claude Code keeps it as
/// <c>&lt;Claude config&gt;/projects/&lt;key of the folder it ran in&gt;/&lt;session id&gt;.jsonl</c>, which no other machine
/// sees, so when a turn ends Darg copies it into the agent's own <c>session/</c> folder in <c>.darg</c> (<see cref="Keep"/>),
/// and before <c>--resume</c> copies it back under this machine's key if Claude's folder has no copy or a shorter one
/// (<see cref="Bring"/>). Only the <c>.jsonl</c>: the resume spike (docs/resume-spike-findings.md) found the side folder
/// of the same name (tool-results, subagents) isn't needed to carry on, and that Claude looks under no key but its own
/// folder's. Everything goes through <see cref="UserHome"/>, so tests never touch the real ~/.claude.</summary>
public static class SessionCarry
{
    /// <summary>The folder in an agent's own folder that holds its conversation.</summary>
    public const string FolderName = "session";

    /// <summary>Where Claude Code keeps its conversations on this machine.</summary>
    public static string Projects(IEnvironment env) => Path.Combine(UserHome.ClaudeConfig(env), "projects");

    /// <summary>An agent's <c>session/</c>, given its own folder (<see cref="AgentStore.AgentFolder"/>).</summary>
    public static string SessionFolder(string agentFolder) => Path.Combine(agentFolder, FolderName);

    /// <summary>The key Claude Code files a folder's sessions under (measured on Claude Code 2.1.326, RES-0002): the
    /// folder's real path (<see cref="RealPath"/>) with every UTF-16 character that isn't an ASCII letter or digit
    /// turned into '-'; over 200 characters, the first 200, '-' and the base-36 absolute value of the path's
    /// Java-style string hash (<c>h = 31h + c</c>, 32-bit).</summary>
    public static string Key(string folder) => KeyOf(RealPath(folder));

    /// <summary><see cref="Key"/> of a path already in Claude's spelling (no link resolving): for tests and the spike.</summary>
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

    /// <summary>The conversation file Claude reads and writes for <paramref name="sessionId"/> run in <paramref name="cwd"/>.</summary>
    public static string ConversationFile(string projects, string cwd, string sessionId) =>
        Path.Combine(projects, Key(cwd), sessionId + ".jsonl");

    /// <summary>What a copy did.</summary>
    public enum Outcome
    {
        /// <summary>Nothing to copy: Claude has no conversation for it here (turn end), or both copies already match.</summary>
        Nothing,
        /// <summary>Copied whole.</summary>
        Copied,
        /// <summary>Turn end (WOR-0324): the kept copy was what Claude's file starts with, so only what it grew by was
        /// added to it.</summary>
        Appended,
        /// <summary>Before a resume: this machine's copy is as long as the saved one or longer, so it stays.</summary>
        KeptLocal,
        /// <summary>Before a resume: nothing saved in <c>session/</c> to bring.</summary>
        NoneSaved,
        /// <summary>The copy failed (a file in use, no room); the agent goes on without it.</summary>
        Failed,
    }

    /// <summary>When a turn ends: copy Claude's conversation into the agent's <c>session/</c>, replacing any older
    /// conversation of it there (a fresh session after a failed resume leaves one). Claude's file is found under the
    /// key of <paramref name="cwd"/>, else under any key (a session id is unique; a cwd Darg spells differently from
    /// how Claude resolved it still finds it). A conversation only grows, so when the kept copy is shorter and is,
    /// byte for byte, what Claude's file starts with, only the rest is appended to it (WOR-0324: a turn adds a few KB to
    /// a file of up to 4 MB); shorter, or different anywhere, it is copied whole.</summary>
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

    /// <summary>Before <c>--resume</c>: if Claude's folder here has no copy of the conversation under the key of
    /// <paramref name="cwd"/> (where Claude will look), or a shorter one, copy the agent's saved one in.</summary>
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

    /// <summary>The token totals a <c>--resume</c> of <paramref name="sessionId"/> run in <paramref name="cwd"/> carries on
    /// from (WOR-0249, <see cref="TokenTally.CostState"/>), read from Claude's conversation file here. Run after
    /// <see cref="Bring"/>, so a conversation brought in from another machine is read as Claude will read it.</summary>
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

    /// <summary>Appends to <paramref name="to"/> what <paramref name="from"/> holds past its length, if <paramref name="to"/>
    /// is what <paramref name="from"/> starts with; false, writing nothing, if it isn't. Read in full on both sides
    /// (reads are cheap next to the write and the sync a whole copy costs), so a change anywhere earlier is caught. The
    /// tail is taken as it is at the moment of reading and written in one go.</summary>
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
        // what Claude has written by now; a line it is still writing is finished by the next turn's append
        using var tail = new MemoryStream();
        source.CopyTo(tail);
        target.Seek(0, SeekOrigin.End);
        target.Write(tail.GetBuffer(), 0, (int)tail.Length);
        target.Flush(flushToDisk: false);
        return true;
    }

    /// <summary>Through a file beside the target, so a reader (Claude resuming, a sync) never sees half a copy.</summary>
    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var tmp = to + ".copying";
        File.Copy(from, tmp, overwrite: true);
        File.Move(tmp, to, overwrite: true);
    }

    // ---- In the background, one copy at a time, in the order asked: a resume's Bring waits behind the Keep of the turn
    // before it, so it never compares against half a copy.

    static readonly object Gate = new();
    static Task _chain = Task.CompletedTask;

    /// <summary><see cref="Keep"/> in the background. <paramref name="stillSaved"/> is asked before and after: an agent
    /// forgotten meanwhile gets no copy, and one forgotten during it has its folder (the copy made it again) removed.</summary>
    public static Task<Outcome> KeepLater(string projects, string cwd, string sessionId, string agentFolder, Func<bool> stillSaved) =>
        Then(() =>
        {
            if (!stillSaved()) return Outcome.Nothing;
            var done = Keep(projects, cwd, sessionId, agentFolder);
            if (!stillSaved()) Forget(agentFolder);
            return done;
        });

    /// <summary><see cref="Bring"/> in the background, after any copy asked before it.</summary>
    public static Task<Outcome> BringLater(string projects, string cwd, string sessionId, string agentFolder) =>
        Then(() => Bring(projects, cwd, sessionId, agentFolder));

    static Task<Outcome> Then(Func<Outcome> copy)
    {
        lock (Gate)
        {
            var next = _chain.ContinueWith(_ =>
            {
                try { return copy(); }
                catch (Exception) { return Outcome.Failed; } // a copy must never take an agent down
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _chain = next;
            return next;
        }
    }

    /// <summary>A forgotten agent's <c>session/</c>, and its folder once nothing else is in it.</summary>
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

    /// <summary>Wait for every copy asked so far (tests, and closing the app).</summary>
    public static void Flush(TimeSpan? timeout = null)
    {
        Task chain;
        lock (Gate) chain = _chain;
        try { chain.Wait(timeout ?? TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
    }

    // ---- The folder as Claude Code names it: it keys the real path (RES-0002, 2026-11-29): a junction resolved to its
    // target, every folder in its true case, no trailing separator. A folder that doesn't exist keeps its full path.

    /// <summary>The real path of a folder, as Claude Code resolves its working folder.</summary>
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
    static extern IntPtr realpath(byte[] path, IntPtr resolved);   // a NUL-ended UTF-8 string

    [DllImport("libc", EntryPoint = "free")]
    static extern void free(IntPtr p);
}
