using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Darg.Core.Platform;

public static class Updater
{
    public const string SourceFile = "source.txt";

    public static string InstallFolder => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    public static string? SourceRepo(IFileStore files, string? installFolder = null)
    {
        var file = Path.Combine(installFolder ?? InstallFolder, SourceFile);
        try
        {
            if (!files.Exists(file)) return null;
            var repo = files.ReadAllText(file).Trim();
            return repo.Length > 0 && files.Exists(Path.Combine(repo, "src", "Darg.Desktop", "Darg.Desktop.csproj")) ? repo : null;
        }
        catch (IOException) { return null; }
    }

    public const string StampFile = "built-from.txt";

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".shots", ".claude", "node_modules" };

    public static long SourceStamp(IFileStore files, string repo)
    {
        long newest = 0;
        void Walk(string dir)
        {
            try
            {
                foreach (var f in files.Files(dir))
                    newest = Math.Max(newest, files.Stamp(f).WriteTicks);
                foreach (var d in files.Folders(dir))
                    if (!SkipDirs.Contains(Path.GetFileName(d))) Walk(d);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Walk(Path.Combine(repo, "src"));
        foreach (var f in new[] { "Directory.Build.props", "Directory.Packages.props", "global.json" })
        {
            var path = Path.Combine(repo, f);
            if (files.Exists(path)) newest = Math.Max(newest, files.Stamp(path).WriteTicks);
        }
        return newest;
    }

    public static void WriteStamp(IFileStore files, string folder, long stamp) =>
        files.WriteAllText(Path.Combine(folder, StampFile), stamp.ToString(CultureInfo.InvariantCulture));

    public static bool? HasChanges(IFileStore files, string repo, string installFolder)
    {
        try
        {
            var file = Path.Combine(installFolder, StampFile);
            if (!files.Exists(file) || !long.TryParse(files.ReadAllText(file).Trim(), out var built)) return null;
            return SourceStamp(files, repo) > built;
        }
        catch (IOException) { return null; }
    }

    public static string StagingFolder(string installFolder) => Path.TrimEndingDirectorySeparator(installFolder) + ".next";

    public static bool StagedBuildIsStale(IFileStore files, string repo, string installFolder) =>
        HasChanges(files, repo, StagingFolder(installFolder)) == true;

    public static string RuntimeId =>
        OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64";

    public static ProcessSpec PublishCommand(IEnvironment env, IFileStore files, string repo, string output)
    {
        string[] args = ["publish", Path.Combine(repo, "src", "Darg.Desktop"), "-c", "Release", "-r", RuntimeId,
            "--self-contained", "false", "-o", output, "-v", "q", "--nologo"];
        Dictionary<string, string?>? vars = null;
        if (string.IsNullOrEmpty(env.Variable("NUGET_PACKAGES")) && files.DirectoryExists(@"D:\nuget\packages"))
            vars = new() { ["NUGET_PACKAGES"] = @"D:\nuget\packages" };
        return new ProcessSpec("dotnet", args, WorkingFolder: repo, Env: vars);
    }

    public static async Task<string?> Build(IProcessStarter starter, IEnvironment env, IFileStore files, string repo, string installFolder, Action<string>? progress = null, CancellationToken ct = default)
    {
        using var held = InstalledRebuild.TryLock(files, installFolder);
        if (held is null)
            return "Another build of this copy is running (the live copy's scheduled rebuild, or tools/publish.ps1). Try again in a few minutes.";
        return await BuildInto(starter, env, files, repo, StagingFolder(installFolder), progress, ct);
    }

    public static async Task<string?> BuildInto(IProcessStarter starter, IEnvironment env, IFileStore files, string repo, string staging, Action<string>? progress = null, CancellationToken ct = default)
    {
        try { if (files.DirectoryExists(staging)) files.DeleteTree(staging); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't clear {staging}: {e.Message}"; }

        var stamp = SourceStamp(files, repo);
        var output = new List<string>();
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            lock (output) output.Add(l);
            progress?.Invoke(l.Trim());
        }
        IRunningProcess p;
        try { p = starter.Start(PublishCommand(env, files, repo, staging)); }
        catch (Exception e) { return $"Couldn't run dotnet: {e.Message}"; }
        using var _ = p;
        var reads = Task.WhenAll(Pipes.ReadLines(p.Output, Line, "publish out"), Pipes.ReadLines(p.Error, Line, "publish err"));
        try { await p.WaitForExitAsync(ct); await reads; }
        catch (OperationCanceledException) { p.Kill(entireTree: true); throw; }
        if (p.ExitCode == 0 && files.Exists(Path.Combine(staging, ExeName)))
        {
            try { WriteStamp(files, staging, stamp); } catch (IOException) { }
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

    public static void StartHelper(IProcessStarter starter, IFileStore files, string script, string scriptFile)
    {
        files.CreateDirectory(Path.GetDirectoryName(scriptFile)!);
        files.WriteAllText(scriptFile, script);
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
            files.WriteAllText(cmd, $"@start \"\" /min {pwsh} {args}\r\n");
            starter.Launch(new ProcessSpec("explorer.exe", [cmd]));
        }
    }
}
