using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Platform;

public static class Updater
{
    public const string SourceFile = "source.txt";

    public static string InstallFolder => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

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

    public const string StampFile = "built-from.txt";

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".shots", ".claude", "node_modules" };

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
        File.WriteAllText(Path.Combine(folder, StampFile), stamp.ToString(CultureInfo.InvariantCulture));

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

    public static string StagingFolder(string installFolder) => Path.TrimEndingDirectorySeparator(installFolder) + ".next";

    public static bool StagedBuildIsStale(string repo, string installFolder) =>
        HasChanges(repo, StagingFolder(installFolder)) == true;

    public static string RuntimeId =>
        OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64";

    public static ProcessSpec PublishCommand(string repo, string output)
    {
        string[] args = ["publish", Path.Combine(repo, "src", "Darg.Desktop"), "-c", "Release", "-r", RuntimeId,
            "--self-contained", "false", "-o", output, "-v", "q", "--nologo"];
        Dictionary<string, string?>? env = null;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NUGET_PACKAGES")) && Directory.Exists(@"D:\nuget\packages"))
            env = new() { ["NUGET_PACKAGES"] = @"D:\nuget\packages" };
        return new ProcessSpec("dotnet", args, WorkingFolder: repo, Env: env);
    }

    public static async Task<string?> Build(IProcessStarter starter, string repo, string installFolder, Action<string>? progress = null, CancellationToken ct = default)
    {
        using var held = InstalledRebuild.TryLock(installFolder);
        if (held is null)
            return "Another build of this copy is running (the live copy's scheduled rebuild, or tools/publish.ps1). Try again in a few minutes.";
        return await BuildInto(starter, repo, StagingFolder(installFolder), progress, ct);
    }

    public static async Task<string?> BuildInto(IProcessStarter starter, string repo, string staging, Action<string>? progress = null, CancellationToken ct = default)
    {
        try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't clear {staging}: {e.Message}"; }

        var stamp = SourceStamp(repo);
        var output = new List<string>();
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            lock (output) output.Add(l);
            progress?.Invoke(l.Trim());
        }
        IRunningProcess p;
        try { p = starter.Start(PublishCommand(repo, staging)); }
        catch (Exception e) { return $"Couldn't run dotnet: {e.Message}"; }
        using var _ = p;
        var reads = Task.WhenAll(Pipes.ReadLines(p.Output, Line, "publish out"), Pipes.ReadLines(p.Error, Line, "publish err"));
        try { await p.WaitForExitAsync(ct); await reads; }
        catch (OperationCanceledException) { p.Kill(entireTree: true); throw; }
        if (p.ExitCode == 0 && File.Exists(Path.Combine(staging, ExeName)))
        {
            try { WriteStamp(staging, stamp); } catch (IOException) { }
            return null;
        }
        lock (output) return Failure(output, p.ExitCode);
    }

    public static string Failure(IReadOnlyList<string> output, int exitCode)
    {
        var errors = output.Where(l => l.Contains(" error ", StringComparison.OrdinalIgnoreCase) || l.Contains(": error", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim()).Distinct().Take(8).ToList();
        var shown = errors.Count > 0 ? errors : output.TakeLast(8).Select(l => l.Trim()).ToList();
        return $"The build failed (exit {exitCode}). Nothing was changed.\n" + string.Join("\n", shown);
    }

    public static string ExeName => OperatingSystem.IsWindows() ? "Darg.Desktop.exe" : "Darg.Desktop";

    public static string HelperScript(int pid, string exe, IReadOnlyList<string> args, string? staging, string install, string failedFile)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine(CultureInfo.InvariantCulture, $"try {{ Wait-Process -Id {pid} -Timeout 120 }} catch {{ }}");
        sb.AppendLine("foreach ($v in 'DARG_AGENT', 'DARG_AGENT_CWD', 'DARG_ADD_FOLDER') { Remove-Item -LiteralPath \"Env:$v\" -ErrorAction SilentlyContinue }");
        if (staging is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"$staging = {Q(staging)}; $install = {Q(install)}; $err = $null");
            sb.AppendLine("for ($i = 0; $i -lt 10; $i++) {");
            sb.AppendLine("  try { Copy-Item -Path (Join-Path ([WildcardPattern]::Escape($staging)) '*') -Destination $install -Recurse -Force; $err = $null; break }");
            sb.AppendLine("  catch { $err = $_; Start-Sleep -Seconds 1 }");
            sb.AppendLine("}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"if ($err) {{ Set-Content -LiteralPath {Q(failedFile)} -Value \"The new build was made but couldn't be copied into $install, so this may be the old build, or a mix of the two: run tools/publish.ps1 from a terminal to be sure.`n$err\" }}");
            sb.AppendLine("else { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }");
        }
        var argList = args.Count == 0 ? "" : " -ArgumentList @(" + string.Join(", ", args.Select(a => Q(a.Contains(' ') ? $"\"{a}\"" : a))) + ")";
        var window = OperatingSystem.IsWindows() ? " -WindowStyle Normal" : "";
        var pauses = string.Join(", ", StartFailure.Pauses.Select(p => ((int)p.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        sb.AppendLine(CultureInfo.InvariantCulture, $"foreach ($pause in @(0, {pauses})) {{");
        sb.AppendLine("  Start-Sleep -Seconds $pause");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  try {{ $app = Start-Process -FilePath {Q(exe)}{argList} -WorkingDirectory {Q(Path.GetDirectoryName(exe) ?? install)}{window} -PassThru }} catch {{ continue }}");
        sb.AppendLine("  try { $null = $app.Handle; $died = $app.WaitForExit(30000) -and ($app.ExitCode -lt 0 -or $app.ExitCode -gt 255) } catch { $died = $false }");
        sb.AppendLine("  if ($died) { continue }");
        sb.AppendLine("  break");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static void StartHelper(IProcessStarter starter, string script, string scriptFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(scriptFile)!);
        File.WriteAllText(scriptFile, script);
        var pwsh = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var args = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptFile}\"";
        if (!OperatingSystem.IsWindows())
        {
            starter.Launch(new ProcessSpec(pwsh, RawArgs: args));
            return;
        }
        try { ChildProcesses.StartOutsideJob(pwsh, args); }
        catch (System.ComponentModel.Win32Exception)
        {
            var cmd = Path.ChangeExtension(scriptFile, ".cmd");
            File.WriteAllText(cmd, $"@start \"\" /min {pwsh} {args}\r\n");
            starter.Launch(new ProcessSpec("explorer.exe", [cmd]));
        }
    }
}
