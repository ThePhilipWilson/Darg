using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Platform;

/// <summary>Restart Darg, or rebuild it from its repo and restart into the new build.
///
/// An update builds into a folder beside the install (<c>&lt;install&gt;.next</c>) while Darg
/// keeps running, so a build that fails changes nothing and says why. Only once it has built does
/// Darg start a small helper outside its own job (everything in the job dies with Darg), close,
/// and leave the helper to wait for it to go, copy the new build over the old and start it again.
///
/// Where the source is: <c>source.txt</c> in the install folder, written by tools/publish.ps1. A copy
/// without one (a debug build in bin/) can restart but not update.</summary>
public static class Updater
{
    public const string SourceFile = "source.txt";

    /// <summary>The folder this copy of Darg runs from.</summary>
    public static string InstallFolder => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    /// <summary>The repo this copy was published from, if it was published by tools/publish.ps1 and the
    /// repo is still there.</summary>
    public static string? SourceRepo(string? installFolder = null)
    {
        var file = Path.Combine(installFolder ?? InstallFolder, SourceFile);
        try
        {
            if (!File.Exists(file)) return null;
            var repo = File.ReadAllText(file).Trim();
            return repo.Length > 0 && File.Exists(Path.Combine(repo, "src", "Darg.Desktop", "Darg.Desktop.csproj")) ? repo : null;
        }
        catch (IOException) { return null; }
    }

    /// <summary>Written beside the exe by every build: the newest source change it was built from, in ticks.</summary>
    public const string StampFile = "built-from.txt";

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".shots", ".claude", "node_modules" };

    /// <summary>When anything under the repo's src/ (bar build output) last changed, in UTC ticks: what a
    /// build is made from. Committing, switching branch or merging all touch the files, so they count.</summary>
    public static long SourceStamp(string repo)
    {
        long newest = 0;
        void Walk(string dir)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                    newest = Math.Max(newest, File.GetLastWriteTimeUtc(f).Ticks);
                foreach (var d in Directory.EnumerateDirectories(dir))
                    if (!SkipDirs.Contains(Path.GetFileName(d))) Walk(d);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Walk(Path.Combine(repo, "src"));
        foreach (var f in new[] { "Directory.Build.props", "Directory.Packages.props", "global.json" })
        {
            var path = Path.Combine(repo, f);
            if (File.Exists(path)) newest = Math.Max(newest, File.GetLastWriteTimeUtc(path).Ticks);
        }
        return newest;
    }

    public static void WriteStamp(string folder, long stamp) =>
        File.WriteAllText(Path.Combine(folder, StampFile), stamp.ToString());

    /// <summary>Is there anything in the repo this install doesn't have? Null when it can't be told (an install
    /// from before builds were stamped), so the caller offers the update without claiming either way.</summary>
    public static bool? HasChanges(string repo, string installFolder)
    {
        try
        {
            var file = Path.Combine(installFolder, StampFile);
            if (!File.Exists(file) || !long.TryParse(File.ReadAllText(file).Trim(), out var built)) return null;
            return SourceStamp(repo) > built;
        }
        catch (IOException) { return null; }
    }

    /// <summary>Where an update is built before it replaces the install.</summary>
    public static string StagingFolder(string installFolder) => Path.TrimEndingDirectorySeparator(installFolder) + ".next";

    /// <summary>Has the repo changed since the update waiting in the staging folder was built (WOR-0104)? Then
    /// restarting into it would leave those changes out, so the menu offers to build again.</summary>
    public static bool StagedBuildIsStale(string repo, string installFolder) =>
        HasChanges(repo, StagingFolder(installFolder)) == true;

    public static string RuntimeId =>
        OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64";

    /// <summary>The same publish tools/publish.ps1 runs, into <paramref name="output"/>.</summary>
    public static ProcessStartInfo PublishCommand(string repo, string output)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repo,
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "publish", Path.Combine(repo, "src", "Darg.Desktop"), "-c", "Release", "-r", RuntimeId,
                     "--self-contained", "false", "-o", output, "-v", "q", "--nologo" })
            psi.ArgumentList.Add(a);
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NUGET_PACKAGES")) && Directory.Exists(@"D:\nuget\packages"))
            psi.Environment["NUGET_PACKAGES"] = @"D:\nuget\packages"; // C: is small; the cache lives on D:
        return psi;
    }

    /// <summary>Build the update into the staging folder. Returns null when it built, else what went wrong
    /// (the error lines, or the tail of the output).</summary>
    public static async Task<string?> Build(string repo, string installFolder, Action<string>? progress = null, CancellationToken ct = default)
    {
        // the live copy's scheduled rebuild of this install (WOR-0260) and tools/publish.ps1 hold the same lock
        using var held = InstalledRebuild.TryLock(installFolder);
        if (held is null)
            return "Another build of this copy is running (the live copy's scheduled rebuild, or tools/publish.ps1). Try again in a few minutes.";
        return await BuildInto(repo, StagingFolder(installFolder), progress, ct);
    }

    /// <summary>Publish <paramref name="repo"/> into <paramref name="staging"/> (emptied first) and stamp it. Null when it
    /// built, else what went wrong.</summary>
    public static async Task<string?> BuildInto(string repo, string staging, Action<string>? progress = null, CancellationToken ct = default)
    {
        try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't clear {staging}: {e.Message}"; }

        var stamp = SourceStamp(repo); // before the build, so an edit made during it still counts as new
        var output = new List<string>();
        using var p = new Process { StartInfo = PublishCommand(repo, staging) };
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            lock (output) output.Add(l);
            progress?.Invoke(l.Trim());
        }
        try { p.Start(); }
        catch (Exception e) { return $"Couldn't run dotnet: {e.Message}"; }
        // WOR-0331: read on threads of their own, as every child's pipes are (BeginOutputReadLine held pool threads)
        var reads = Task.WhenAll(Pipes.ReadLines(p.StandardOutput, Line, "publish out"), Pipes.ReadLines(p.StandardError, Line, "publish err"));
        try { await p.WaitForExitAsync(ct); await reads; }
        catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch (Exception) { } throw; }
        if (p.ExitCode == 0 && File.Exists(Path.Combine(staging, ExeName)))
        {
            try { WriteStamp(staging, stamp); } catch (IOException) { }
            return null;
        }
        lock (output) return Failure(output, p.ExitCode);
    }

    /// <summary>What to show for a failed build: its error lines (each once), else its last lines.</summary>
    public static string Failure(IReadOnlyList<string> output, int exitCode)
    {
        var errors = output.Where(l => l.Contains(" error ", StringComparison.OrdinalIgnoreCase) || l.Contains(": error", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim()).Distinct().Take(8).ToList();
        var shown = errors.Count > 0 ? errors : output.TakeLast(8).Select(l => l.Trim()).ToList();
        return $"The build failed (exit {exitCode}). Nothing was changed.\n" + string.Join("\n", shown);
    }

    public static string ExeName => OperatingSystem.IsWindows() ? "Darg.Desktop.exe" : "Darg.Desktop";

    /// <summary>The helper that outlives Darg: waits for process <paramref name="pid"/> to end, copies
    /// <paramref name="staging"/> over <paramref name="install"/> if given (a few tries, as files can stay
    /// locked a moment after exit), and starts <paramref name="exe"/> again, old build or new. If the copy
    /// fails it writes why to <paramref name="failedFile"/>, which the restarted Darg shows.</summary>
    public static string HelperScript(int pid, string exe, IReadOnlyList<string> args, string? staging, string install, string failedFile)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"try {{ Wait-Process -Id {pid} -Timeout 120 }} catch {{ }}");
        // dev hooks would start their agent or open Setup a second time
        sb.AppendLine("foreach ($v in 'DARG_AGENT', 'DARG_AGENT_CWD', 'DARG_ADD_FOLDER') { Remove-Item -LiteralPath \"Env:$v\" -ErrorAction SilentlyContinue }");
        if (staging is not null)
        {
            sb.AppendLine($"$staging = {Q(staging)}; $install = {Q(install)}; $err = $null");
            sb.AppendLine("for ($i = 0; $i -lt 10; $i++) {");
            sb.AppendLine("  try { Copy-Item -Path (Join-Path ([WildcardPattern]::Escape($staging)) '*') -Destination $install -Recurse -Force; $err = $null; break }");
            sb.AppendLine("  catch { $err = $_; Start-Sleep -Seconds 1 }");
            sb.AppendLine("}");
            sb.AppendLine($"if ($err) {{ Set-Content -LiteralPath {Q(failedFile)} -Value \"The new build was made but couldn't be copied into $install, so this may be the old build, or a mix of the two: run tools/publish.ps1 from a terminal to be sure.`n$err\" }}");
            sb.AppendLine("else { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }");
        }
        var argList = args.Count == 0 ? "" : " -ArgumentList @(" + string.Join(", ", args.Select(a => Q(a.Contains(' ') ? $"\"{a}\"" : a))) + ")";
        var window = OperatingSystem.IsWindows() ? " -WindowStyle Normal" : "";
        // WOR-0395: on a machine at its commit limit Windows can refuse the start (Start-Process throws) or the app can
        // die before it runs (an NTSTATUS exit code such as 0xC000012D within moments; see StartFailure): try again
        // after each pause, so the app isn't left closed. An app that ends by itself with its own code is left be.
        var pauses = string.Join(", ", StartFailure.Pauses.Select(p => ((int)p.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        sb.AppendLine($"foreach ($pause in @(0, {pauses})) {{");
        sb.AppendLine("  Start-Sleep -Seconds $pause");
        sb.AppendLine($"  try {{ $app = Start-Process -FilePath {Q(exe)}{argList} -WorkingDirectory {Q(Path.GetDirectoryName(exe) ?? install)}{window} -PassThru }} catch {{ continue }}");
        // its handle taken at once, or a process that has already ended has no exit code to read
        // 30 s: the helper is hidden and outlives Darg anyway, and a Store pwsh took over 5 s just to start on a loaded machine
        sb.AppendLine("  try { $null = $app.Handle; $died = $app.WaitForExit(30000) -and ($app.ExitCode -lt 0 -or $app.ExitCode -gt 255) } catch { $died = $false }");
        sb.AppendLine("  if ($died) { continue }");
        sb.AppendLine("  break");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Write the helper to <paramref name="scriptFile"/> and start it, outside Darg's job so
    /// it lives on once Darg closes.</summary>
    public static void StartHelper(string script, string scriptFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(scriptFile)!);
        File.WriteAllText(scriptFile, script);
        var pwsh = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var args = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptFile}\"";
        if (!OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo(pwsh, args) { UseShellExecute = false });
            return;
        }
        try { ChildProcesses.StartOutsideJob(pwsh, args); }
        catch (System.ComponentModel.Win32Exception)
        {
            // Darg is itself inside a job that won't let children leave (started from a shell that runs
            // in one): have Explorer, which is outside it, start the helper instead
            var cmd = Path.ChangeExtension(scriptFile, ".cmd");
            File.WriteAllText(cmd, $"@start \"\" /min {pwsh} {args}\r\n");
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { cmd }, UseShellExecute = false });
        }
    }
}
