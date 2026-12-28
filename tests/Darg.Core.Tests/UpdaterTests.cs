#pragma warning disable RS0030, SEAM001 // contract test of Updater, whose real file copy and real process start are the thing under test
using Darg.Core.Platform.Adapters;
using System.Diagnostics;
using Darg.Core;

namespace Darg.Core.Tests;

public sealed class UpdaterTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-update-").FullName;

    [Fact]
    public void Knows_its_repo_only_from_a_source_file_naming_a_real_one()
    {
        var install = Directory.CreateDirectory(Path.Combine(_dir, "install")).FullName;
        var repo = Path.Combine(_dir, "repo");
        Assert.Null(Updater.SourceRepo(DiskFileStore.Instance, install));

        File.WriteAllText(Path.Combine(install, Updater.SourceFile), repo + "\r\n");
        Assert.Null(Updater.SourceRepo(DiskFileStore.Instance, install));

        Directory.CreateDirectory(Path.Combine(repo, "src", "Darg.Desktop"));
        File.WriteAllText(Path.Combine(repo, "src", "Darg.Desktop", "Darg.Desktop.csproj"), "<Project/>");
        Assert.Equal(repo, Updater.SourceRepo(DiskFileStore.Instance, install));
    }

    [Fact]
    public void Says_whether_the_repo_changed_since_the_build_was_made()
    {
        var install = Directory.CreateDirectory(Path.Combine(_dir, "install2")).FullName;
        var repo = Path.Combine(_dir, "repo2");
        var src = Directory.CreateDirectory(Path.Combine(repo, "src", "App")).FullName;
        var cs = Path.Combine(src, "A.cs");
        File.WriteAllText(cs, "class A {}");
        Assert.Null(Updater.HasChanges(DiskFileStore.Instance, repo, install));

        Updater.WriteStamp(DiskFileStore.Instance, install, Updater.SourceStamp(DiskFileStore.Instance, repo));
        Assert.False(Updater.HasChanges(DiskFileStore.Instance, repo, install));

        Directory.CreateDirectory(Path.Combine(src, "bin"));
        File.WriteAllText(Path.Combine(src, "bin", "x.dll"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(src, "bin", "x.dll"), DateTime.UtcNow.AddHours(1));
        Assert.False(Updater.HasChanges(DiskFileStore.Instance, repo, install));

        File.SetLastWriteTimeUtc(cs, DateTime.UtcNow.AddMinutes(5));
        Assert.True(Updater.HasChanges(DiskFileStore.Instance, repo, install));
    }

    [Fact]
    public void A_built_update_goes_stale_when_the_repo_changes_after_it()
    {
        var install = Directory.CreateDirectory(Path.Combine(_dir, "install3")).FullName;
        var staging = Directory.CreateDirectory(Updater.StagingFolder(install)).FullName;
        var repo = Path.Combine(_dir, "repo3");
        var src = Directory.CreateDirectory(Path.Combine(repo, "src", "App")).FullName;
        var cs = Path.Combine(src, "A.cs");
        File.WriteAllText(cs, "class A {}");
        File.SetLastWriteTimeUtc(cs, DateTime.UtcNow.AddMinutes(-10));
        Updater.WriteStamp(DiskFileStore.Instance, install, Updater.SourceStamp(DiskFileStore.Instance, repo) - 1);

        Assert.False(Updater.StagedBuildIsStale(DiskFileStore.Instance, repo, install));
        Updater.WriteStamp(DiskFileStore.Instance, staging, Updater.SourceStamp(DiskFileStore.Instance, repo));
        Assert.False(Updater.StagedBuildIsStale(DiskFileStore.Instance, repo, install));

        File.SetLastWriteTimeUtc(cs, DateTime.UtcNow);
        Assert.True(Updater.StagedBuildIsStale(DiskFileStore.Instance, repo, install));
        Assert.True(Updater.HasChanges(DiskFileStore.Instance, repo, install));
    }

    [Fact]
    public void A_failed_build_shows_its_errors_once_else_its_last_lines()
    {
        var output = new[] { "Restoring...", "x.cs(3,1): error CS1002: ; expected [a.csproj]", "x.cs(3,1): error CS1002: ; expected [a.csproj]", "done" };
        var shown = Updater.Failure(output, 1);
        Assert.Contains("Nothing was changed", shown);
        Assert.Single(shown.Split('\n'), l => l.Contains("CS1002"));
        Assert.DoesNotContain("Restoring", shown);
        Assert.Contains("done", Updater.Failure(["Restoring...", "done"], 1));
    }

    [Fact]
    public void The_helper_copies_the_new_build_in_and_starts_the_app_again()
    {
        if (!OperatingSystem.IsWindows()) return;
        var install = Directory.CreateDirectory(Path.Combine(_dir, "install")).FullName;
        File.WriteAllText(Path.Combine(install, "app.dll"), "old");
        File.WriteAllText(Path.Combine(install, Updater.SourceFile), "repo");
        var staging = Directory.CreateDirectory(Updater.StagingFolder(install)).FullName;
        File.WriteAllText(Path.Combine(staging, "app.dll"), "new");
        Directory.CreateDirectory(Path.Combine(staging, "runtimes"));
        File.WriteAllText(Path.Combine(staging, "runtimes", "x.dll"), "new");
        var marker = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "with space")).FullName, "started.txt");
        var failed = Path.Combine(_dir, "failed.txt");

        using var gone = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        gone.WaitForExit();
        var pwsh = FindOnPath("pwsh.exe");
        var script = Updater.HelperScript(gone.Id, pwsh,
            ["-NoProfile", "-Command", $"Set-Content -LiteralPath '{marker}' -Value ok"], staging, install, failed);
        RunHelper(pwsh, script);

        Assert.Equal("new", File.ReadAllText(Path.Combine(install, "app.dll")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, "runtimes", "x.dll")));
        Assert.Equal("repo", File.ReadAllText(Path.Combine(install, Updater.SourceFile)));
        Assert.False(Directory.Exists(staging));
        Assert.False(File.Exists(failed));
        Assert.True(Appears(marker, out var took), $"the app wasn't started again ({took.TotalSeconds:0} s)");
    }

    [Fact]
    public void The_helper_starts_the_app_again_when_Windows_could_not_start_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var install = Directory.CreateDirectory(Path.Combine(_dir, "install")).FullName;
        var tries = Path.Combine(_dir, "tries.txt");
        var marker = Path.Combine(_dir, "started.txt");
        using var gone = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        gone.WaitForExit();
        var pwsh = FindOnPath("pwsh.exe");
        var app = $"Add-Content -LiteralPath '{tries}' -Value x; if (@(Get-Content -LiteralPath '{tries}').Count -lt 2) {{ exit -1073741523 }}; Set-Content -LiteralPath '{marker}' -Value ok";
        RunHelper(pwsh, Updater.HelperScript(gone.Id, pwsh, ["-NoProfile", "-Command", app], null, install, Path.Combine(_dir, "failed.txt")));

        Assert.True(Appears(marker, out var took), $"the app wasn't started again after Windows couldn't start it ({took.TotalSeconds:0} s)");
        Assert.Equal(2, File.ReadAllLines(tries).Length);
    }

    void RunHelper(string pwsh, string script)
    {
        var file = Path.Combine(_dir, "restart.ps1");
        File.WriteAllText(file, script);
        foreach (var pause in StartFailure.Pauses.Prepend(TimeSpan.Zero))
        {
            Thread.Sleep(pause);
            using var run = Process.Start(new ProcessStartInfo(pwsh, $"-NoProfile -NonInteractive -File \"{file}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            Assert.True(run.WaitForExit(180_000), "the helper ran past 3 minutes");
            if (!StartFailure.Is(run.ExitCode, "", "")) return;
        }
    }

    static bool Appears(string marker, out TimeSpan took)
    {
        var waited = Stopwatch.StartNew();
        while (!File.Exists(marker) && waited.Elapsed < Loaded) Thread.Sleep(100);
        took = waited.Elapsed;
        return File.Exists(marker);
    }

    static readonly TimeSpan Loaded = TimeSpan.FromMinutes(2);

    static string FindOnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists) ?? exe;

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (Exception) { } }
}
