using System.Globalization;

namespace Darg.Core.Platform;

/// <summary>Keeping the installed copy current while the live copy runs (WOR-0260). The live copy (tools/live.ps1) takes
/// changes as it runs, but the installed one only through ⟳ Update or tools/publish.ps1, so while Philip used the live copy
/// the installed one drifted days behind. The live copy now rebuilds it on a schedule (<see cref="Due"/>):
///
/// <list type="bullet">
/// <item>nothing when the installed copy's repo hasn't changed since it was built (<see cref="Updater.HasChanges"/>);</item>
/// <item>nothing while the installed copy is open (<see cref="InUse"/>): its files are locked, and replacing them under it
/// would strand its agents; it is looked at again before anything is copied, as it may have been opened during the build;</item>
/// <item>nothing while another build of it runs (<see cref="TryLock"/>: this, ⟳ Update and tools/publish.ps1 all hold
/// <c>&lt;install&gt;.lock</c> while they build);</item>
/// <item>else the same publish ⟳ Update runs, into a folder of its own beside the install (<see cref="StagingFolder"/>), so a
/// failed build changes nothing, then copied over the install with its stamp last, so a copy cut short reads as behind and
/// is done again next time. What else is in the install folder (the web view's data) stays.</item>
/// </list>
///
/// Every look is a line in <see cref="LogFile"/> (<c>installed-rebuild.log</c> beside instance.json), which is also how the
/// next look is timed, so a live copy that dotnet watch restarts often still gets round to it.</summary>
public static class InstalledRebuild
{
    /// <summary>Minutes between looks when settings.json says nothing: an hour keeps the installed copy within a morning's
    /// work of the repo, and a Release publish (a minute or two of CPU) at most once an hour is no burden.</summary>
    public const int DefaultMinutes = 60;

    /// <summary>How long after the live copy starts before its first look, so a start-up isn't slowed by a build.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(2);

    public enum Outcome { Rebuilt, UpToDate, InUse, Busy, NoInstall, Failed }

    /// <summary>One look: when, what came of it, and the words for the menu and the log.</summary>
    public sealed record Result(DateTime At, Outcome Outcome, string Text)
    {
        /// <summary>The words the ⟳ menu shows for it.</summary>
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

    public static string LogFile(string? instanceFolder = null) => Path.Combine(instanceFolder ?? InstanceConfig.Folder(), "installed-rebuild.log");
    public static string LockFile(string install) => Path.TrimEndingDirectorySeparator(install) + ".lock";
    public static string StagingFolder(string install) => Path.TrimEndingDirectorySeparator(install) + ".rebuild";

    /// <summary>Hold the install's build lock, or null when something else holds it. Dispose to let it go.</summary>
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

    /// <summary>Is the installed copy open? A copy of Darg running from its folder, or its exe locked (a running exe can't be
    /// opened for writing on Windows, which also catches a copy this process can't look into).</summary>
    public static bool InUse(string install)
    {
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install)) + Path.DirectorySeparatorChar;
        if (Copies.OthersRunning().Any(e => e.StartsWith(dir, StringComparison.OrdinalIgnoreCase))) return true;
        var exe = Path.Combine(install, Updater.ExeName);
        if (!File.Exists(exe)) return false;
        try { using (new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; } // read-only for other reasons: the copy says so if it fails
    }

    /// <summary>When the next look is due: <paramref name="minutes"/> after the last (from the log), and never before
    /// <see cref="StartGrace"/> has passed since <paramref name="started"/>. Null when off (0 minutes or less).</summary>
    public static DateTime? Due(Result? last, DateTime started, int minutes)
    {
        if (minutes <= 0) return null;
        var grace = started + StartGrace;
        if (last is null) return grace;
        var next = last.At + TimeSpan.FromMinutes(minutes);
        return next > grace ? next : grace;
    }

    /// <summary>Look once: rebuild the installed copy at <paramref name="install"/> when it is behind its repo and not open.
    /// <paramref name="inUse"/> and <paramref name="build"/> are <see cref="InUse"/> and <see cref="Updater.BuildInto"/> but
    /// for the tests. Never throws; every outcome is written to <paramref name="log"/> when given.</summary>
    public static async Task<Result> Run(string? install, string? log = null, Func<string, bool>? inUse = null,
        Func<string, string, Action<string>?, CancellationToken, Task<string?>>? build = null,
        Action<string>? progress = null, CancellationToken ct = default, IProcessStarter? processes = null)
    {
        Result Done(Outcome o, string text)
        {
            var r = new Result(DateTime.Now, o, text);
            if (log is not null) Append(log, r);
            return r;
        }
        inUse ??= InUse;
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
            // it may have been opened while the build ran
            if (inUse(install)) { Delete(staging); return Done(Outcome.InUse, $"{install} was opened during the build; the build was thrown away"); }
            if (CopyIn(staging, install) is { } copyError)
                return Done(Outcome.Failed, $"built, but couldn't be copied into {install} (it may be a mix until next time): {copyError}");
            Delete(staging);
            return Done(Outcome.Rebuilt, $"{install} rebuilt from {repo}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return Done(Outcome.Failed, e.Message); }
    }

    /// <summary>Copy the build in, its stamp last (a copy cut short then reads as behind), a few tries per file since one can
    /// stay locked a moment. Null when it all went in, else the first file that wouldn't.</summary>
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

    /// <summary>Add a look to the log (time, outcome, text, tab-separated), keeping the last <see cref="KeepLines"/>.</summary>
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

    /// <summary>The looks in the log, oldest first; lines it can't read are left out.</summary>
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
