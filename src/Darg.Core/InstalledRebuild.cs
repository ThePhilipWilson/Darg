using System.Globalization;

namespace Darg.Core.Platform;

public static class InstalledRebuild
{
    public const int DefaultMinutes = 60;

    public static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(2);

    public enum Outcome { Rebuilt, UpToDate, InUse, Busy, NoInstall, Failed }

    public sealed record Result(DateTime At, Outcome Outcome, string Text)
    {
        public string Said => Outcome switch
        {
            Outcome.Rebuilt => "rebuilt",
            Outcome.UpToDate => "already up to date",
            Outcome.InUse => "skipped, the installed copy was open",
            Outcome.Busy => "skipped, another build of it was running",
            Outcome.NoInstall => "skipped, no installed copy found",
            _ => "the build failed",
        };
    }

    public static string LogFile(string instanceFolder) => Path.Combine(instanceFolder, "installed-rebuild.log");
    public static string LockFile(string install) => Path.TrimEndingDirectorySeparator(install) + ".lock";
    public static string StagingFolder(string install) => Path.TrimEndingDirectorySeparator(install) + ".rebuild";

    public static IDisposable? TryLock(string install)
    {
        try
        {
            var path = LockFile(install);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool InUse(string install, IProcessStarter processes, IEnvironment env)
    {
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install)) + Path.DirectorySeparatorChar;
        if (Copies.OthersRunning(processes, env).Any(e => e.StartsWith(dir, StringComparison.OrdinalIgnoreCase))) return true;
        var exe = Path.Combine(install, Updater.ExeName);
        if (!File.Exists(exe)) return false;
        try { using (new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static DateTime? Due(Result? last, DateTime started, int minutes)
    {
        if (minutes <= 0) return null;
        var grace = started + StartGrace;
        if (last is null) return grace;
        var next = last.At + TimeSpan.FromMinutes(minutes);
        return next > grace ? next : grace;
    }

    public static async Task<Result> Run(string? install, string? log = null, Func<string, bool>? inUse = null,
        Func<string, string, Action<string>?, CancellationToken, Task<string?>>? build = null,
        Action<string>? progress = null, CancellationToken ct = default, IProcessStarter? processes = null, IEnvironment? env = null)
    {
        Result Done(Outcome o, string text)
        {
            var r = new Result(DateTime.Now, o, text);
            if (log is not null) Append(log, r);
            return r;
        }
        inUse ??= i => InUse(i, processes ?? throw new ArgumentException("a starter is needed", nameof(processes)), env ?? throw new ArgumentException("an environment is needed", nameof(env)));
        build ??= (r, s, p, c) => Updater.BuildInto(processes ?? throw new ArgumentException("a starter or a build is needed", nameof(processes)), r, s, p, c);
        if (install is null || Updater.SourceRepo(install) is not { } repo)
            return Done(Outcome.NoInstall, install is null ? "no installed copy found" : $"{install} has no source.txt naming a repo");
        try
        {
            if (Updater.HasChanges(repo, install) == false) return Done(Outcome.UpToDate, $"{install} has everything in {repo}");
            if (inUse(install)) return Done(Outcome.InUse, $"{install} is open");
            using var held = TryLock(install);
            if (held is null) return Done(Outcome.Busy, $"{LockFile(install)} is held");

            var staging = StagingFolder(install);
            var error = await build(repo, staging, progress, ct);
            if (error is not null) return Done(Outcome.Failed, error.ReplaceLineEndings(" | "));
            if (inUse(install)) { Delete(staging); return Done(Outcome.InUse, $"{install} was opened during the build; the build was thrown away"); }
            if (CopyIn(staging, install) is { } copyError)
                return Done(Outcome.Failed, $"built, but couldn't be copied into {install} (it may be a mix until next time): {copyError}");
            Delete(staging);
            return Done(Outcome.Rebuilt, $"{install} rebuilt from {repo}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return Done(Outcome.Failed, e.Message); }
    }

    public static string? CopyIn(string staging, string install)
    {
        var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
            .OrderBy(f => string.Equals(Path.GetFileName(f), Updater.StampFile, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var file in files)
        {
            var to = Path.Combine(install, Path.GetRelativePath(staging, file));
            for (var i = 0; ; i++)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to, overwrite: true);
                    break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (i >= 4) return $"{Path.GetRelativePath(staging, file)}: {e.Message}";
                    Thread.Sleep(500);
                }
            }
        }
        return null;
    }

    static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    const int KeepLines = 200;

    public static void Append(string log, Result r)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            var lines = File.Exists(log) ? File.ReadAllLines(log).ToList() : [];
            lines.Add($"{r.At.ToString(TimeFormat, CultureInfo.InvariantCulture)}\t{r.Outcome}\t{r.Text.ReplaceLineEndings(" ")}");
            File.WriteAllLines(log, lines.TakeLast(KeepLines));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static IReadOnlyList<Result> Read(string log)
    {
        try
        {
            if (!File.Exists(log)) return [];
            var list = new List<Result>();
            foreach (var line in File.ReadAllLines(log))
            {
                var parts = line.Split('\t', 3);
                if (parts.Length == 3 && DateTime.TryParseExact(parts[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    && Enum.TryParse<Outcome>(parts[1], out var o))
                    list.Add(new Result(at, o, parts[2]));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
