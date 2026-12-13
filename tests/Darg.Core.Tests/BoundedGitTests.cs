using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

/// <summary>WOR-0436: a git a test helper starts can't hold the run for hours. On 2026-12-08 commit ran out and git and
/// sh.exe started by test helpers never exited, while the helpers waited on them with no bound.</summary>
public sealed class BoundedGitTests
{
    [Fact]
    public void A_process_held_past_its_limit_is_killed_and_the_test_fails_naming_the_command()
    {
        if (!OperatingSystem.IsWindows()) return; // the held process is a cmd ping
        var psi = new ProcessStartInfo("cmd.exe", "/d /c ping -n 60 127.0.0.1 >nul") { CreateNoWindow = true };
        var clock = Stopwatch.StartNew();
        var e = Assert.Throws<TimeoutException>(() => BoundedGit.Run(psi, "git fetch origin (in C:/x)", TimeSpan.FromSeconds(1)));
        Assert.Contains("git fetch origin (in C:/x)", e.Message);
        Assert.Contains("killed", e.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"it took {clock.Elapsed.TotalSeconds:0} s to give up");
    }

    [Fact]
    public void A_git_that_answers_gives_its_output_and_exit_code()
    {
        var (output, _, code) = BoundedGit.Git(null, ["--version"]);
        Assert.Equal(0, code);
        Assert.StartsWith("git version", output);
        var (_, error, bad) = BoundedGit.Git(null, ["no-such-command-wor0436"]);
        Assert.NotEqual(0, bad);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void No_test_helper_waits_on_a_child_without_a_bound()
    {
        var folder = Path.GetDirectoryName(Where())!;
        var offenders = new List<string>();
        // both test projects: the integration tests' own git helpers too (WOR-0459)
        var desktop = Path.Combine(Path.GetDirectoryName(folder)!, "Darg.Desktop.Tests");
        Assert.True(Directory.Exists(desktop), "tests/Darg.Desktop.Tests not found beside " + folder);
        foreach (var file in Directory.EnumerateFiles(folder, "*.cs").Concat(Directory.EnumerateFiles(desktop, "*.cs")))
        {
            if (Path.GetFileName(file) is "BoundedGit.cs" or "BoundedGitTests.cs") continue;
            var n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++;
                // a child's pipe read to its end on the calling thread (an Async read, with the wait bounded, is fine), or git started with its output redirected, outside BoundedGit
                if (Regex.IsMatch(line, @"Standard(Output|Error)\.ReadToEnd(?!Async)")
                    || (line.Contains("ProcessStartInfo(\"git\"") && Regex.IsMatch(line, "Redirect(StandardOutput|StandardError)") && !line.Contains("RedirectStandardInput")))
                    offenders.Add($"{Path.GetFileName(Path.GetDirectoryName(file))}/{Path.GetFileName(file)}:{n}: {line.Trim()}");
            }
        }
        Assert.True(offenders.Count == 0,
            "run these through BoundedGit (WOR-0436), which kills a git held past its limit:\n" + string.Join("\n", offenders));
    }

    static string Where([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
}
