using System.Diagnostics;
using System.Globalization;

namespace Darg.Core.Sync;

public sealed class SyncLock : IDisposable
{
    public const string FileName = "darg-sync.lock";

    public static readonly TimeSpan TakeOverAfter = TimeSpan.FromMinutes(2);

    readonly string _file;
    readonly string _token;
    bool _released;

    SyncLock(string file, string token) { _file = file; _token = token; }

    public static string? FileFor(string folder)
    {
        var dotGit = Path.Combine(folder, ".git");
        if (Directory.Exists(dotGit)) return Path.Combine(dotGit, FileName);
        if (!File.Exists(dotGit)) return null;
        var line = File.ReadLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
        if (line is null) return null;
        var dir = line["gitdir:".Length..].Trim();
        if (!Path.IsPathRooted(dir)) dir = Path.GetFullPath(Path.Combine(folder, dir));
        return Path.Combine(dir, FileName);
    }

    public static SyncLock? Take(string folder, TimeSpan wait, TimeSpan? takeOverAfter = null, TimeSpan? poll = null, CancellationToken cancel = default)
    {
        var file = FileFor(folder) ?? throw new InvalidOperationException($"{folder} isn't a git repository.");
        var until = DateTime.UtcNow + wait;
        while (true)
        {
#pragma warning disable CA2000, IDISP001
            var got = TryTake(file, takeOverAfter ?? TakeOverAfter);
            if (got is not null) return got;
#pragma warning restore CA2000, IDISP001
            if (DateTime.UtcNow >= until || cancel.IsCancellationRequested) return null;
            try { Task.Delay(poll ?? TimeSpan.FromMilliseconds(200), cancel).Wait(cancel); }
            catch (OperationCanceledException) { return null; }
        }
    }

    public sealed record Holder(int Pid, long Started, string Token, DateTimeOffset Taken)
    {
        public string Render() =>
            $"pid {Pid}\nstarted {Started.ToString(CultureInfo.InvariantCulture)}\ntoken {Token}\ntaken {Taken.ToString("o", CultureInfo.InvariantCulture)}\n";

        public static Holder? Parse(string text)
        {
            var d = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split(' ', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
            if (!d.TryGetValue("pid", out var pid) || !int.TryParse(pid, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)) return null;
            long.TryParse(d.GetValueOrDefault("started"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var started);
            DateTimeOffset.TryParse(d.GetValueOrDefault("taken"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken);
            return new Holder(p, started, d.GetValueOrDefault("token") ?? "", taken);
        }

        public static Holder Here(string token) => new(Environment.ProcessId, StartOf(Environment.ProcessId) ?? 0, token, DateTimeOffset.Now);
    }

    public static bool IsLive(Holder h)
    {
        try
        {
            using var p = Process.GetProcessById(h.Pid);
            if (p.HasExited) return false;
            if (h.Started == 0) return true;
            var started = StartOf(p);
            return started is null || Math.Abs(started.Value - h.Started) < TimeSpan.TicksPerSecond;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    static long? StartOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return StartOf(p); }
        catch (ArgumentException) { return null; }
    }

    static long? StartOf(Process p)
    {
        try { return p.StartTime.ToUniversalTime().Ticks; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    static SyncLock? TryTake(string file, TimeSpan takeOverAfter)
    {
        var token = Guid.NewGuid().ToString("N");
        if (Create(file, token)) return new SyncLock(file, token);

        string text;
        DateTime written;
        try { text = ReadShared(file); written = File.GetLastWriteTimeUtc(file); }
        catch (FileNotFoundException) { return Create(file, token) ? new SyncLock(file, token) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        var holder = Holder.Parse(text);
        if (holder is not null && IsLive(holder)) return null;
        var taken = holder is { Taken: var t } && t != default ? t.UtcDateTime : written;
        if (DateTime.UtcNow - taken < takeOverAfter) return null;
        try { File.Delete(file); } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        return Create(file, token) ? new SyncLock(file, token) : null;
    }

    static string ReadShared(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    static bool Create(string file, string token)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var s = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var w = new StreamWriter(s);
            w.Write(Holder.Here(token).Render());
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        if (_released) return;
        _released = true;
        try
        {
            if (File.Exists(_file) && Holder.Parse(ReadShared(_file))?.Token == _token) File.Delete(_file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
