using System.Globalization;
using Darg.Core.Sync.Adapters;

namespace Darg.Core.Sync;

public sealed class SyncLock : IDisposable
{
    public const string FileName = "darg-sync.lock";

    public static readonly TimeSpan TakeOverAfter = TimeSpan.FromMinutes(2);

    readonly IFileStore _files;
    readonly string _file;
    readonly string _token;
    bool _released;

    SyncLock(IFileStore files, string file, string token) { _files = files; _file = file; _token = token; }

    public static string? FileFor(string folder, IFileStore? files = null)
    {
        files ??= SyncLockSeams.Files;
        var dotGit = Path.Combine(folder, ".git");
        if (files.DirectoryExists(dotGit)) return Path.Combine(dotGit, FileName);
        if (!files.Exists(dotGit)) return null;
        var line = files.ReadAllLines(dotGit).FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.Ordinal));
        if (line is null) return null;
        var dir = line["gitdir:".Length..].Trim();
        if (!Path.IsPathRooted(dir)) dir = Path.GetFullPath(Path.Combine(folder, dir));
        return Path.Combine(dir, FileName);
    }

    public static SyncLock? Take(string folder, TimeSpan wait, TimeSpan? takeOverAfter = null, TimeSpan? poll = null, CancellationToken cancel = default, IFileStore? files = null, IProcessProbe? processes = null, TimeProvider? time = null)
    {
        files ??= SyncLockSeams.Files;
        processes ??= SyncLockSeams.Processes;
        time ??= TimeProvider.System;
        var file = FileFor(folder, files) ?? throw new InvalidOperationException($"{folder} isn't a git repository.");
        var started = time.GetTimestamp();
        while (true)
        {
#pragma warning disable CA2000, IDISP001
            var got = TryTake(files, processes, time, file, takeOverAfter ?? TakeOverAfter);
            if (got is not null) return got;
#pragma warning restore CA2000, IDISP001
            if (time.GetElapsedTime(started) >= wait || cancel.IsCancellationRequested) return null;
            try { Task.Delay(poll ?? TimeSpan.FromMilliseconds(200), time, cancel).Wait(cancel); }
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

        public static Holder Here(string token, IProcessProbe? processes = null, TimeProvider? time = null)
        {
            processes ??= SyncLockSeams.Processes;
            return new(processes.CurrentId, processes.Look(processes.CurrentId).StartTicks ?? 0, token, (time ?? TimeProvider.System).GetLocalNow());
        }
    }

    public static bool IsLive(Holder h, IProcessProbe? processes = null)
    {
        var look = (processes ?? SyncLockSeams.Processes).Look(h.Pid);
        if (!look.Alive) return false;
        if (h.Started == 0) return true;
        return look.StartTicks is null || Math.Abs(look.StartTicks.Value - h.Started) < TimeSpan.TicksPerSecond;
    }

    static SyncLock? TryTake(IFileStore files, IProcessProbe processes, TimeProvider time, string file, TimeSpan takeOverAfter)
    {
        var token = Guid.NewGuid().ToString("N");
        if (Create(files, processes, time, file, token)) return new SyncLock(files, file, token);

        string text;
        DateTime written;
        try { text = files.ReadAllTextShared(file); written = files.LastWriteTime(file).ToUniversalTime(); }
        catch (FileNotFoundException) { return Create(files, processes, time, file, token) ? new SyncLock(files, file, token) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        var holder = Holder.Parse(text);
        if (holder is not null && IsLive(holder, processes)) return null;
        var taken = holder is { Taken: var t } && t != default ? t.UtcDateTime : written;
        if (time.GetUtcNow().UtcDateTime - taken < takeOverAfter) return null;
        try { files.Delete(file); } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        return Create(files, processes, time, file, token) ? new SyncLock(files, file, token) : null;
    }

    static bool Create(IFileStore files, IProcessProbe processes, TimeProvider time, string file, string token)
    {
        try { return files.TryCreateNew(file, Holder.Here(token, processes, time).Render()); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        if (_released) return;
        _released = true;
        try
        {
            if (_files.Exists(_file) && Holder.Parse(_files.ReadAllTextShared(_file))?.Token == _token) _files.Delete(_file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}