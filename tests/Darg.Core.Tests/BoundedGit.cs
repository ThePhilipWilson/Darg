using System.Diagnostics;

namespace Darg.Core.Tests;

/// <summary>Every git a test helper starts goes through here (WOR-0436). On 2026-12-08 two full runs side by side hung
/// for 5 hours once commit ran out: git and sh.exe started by helpers never exited and the helpers waited on them with
/// no bound. A git past <see cref="Limit"/> is killed with its children and its test fails naming the command.
/// Linked into the integration tests too.</summary>
static class BoundedGit
{
    /// <summary>Long enough for a clone or a commit on a loaded machine, short enough that a hung run ends.</summary>
    public static TimeSpan Limit = TimeSpan.FromMinutes(3);

    /// <summary>Starts <paramref name="psi"/> (redirect stdout and stderr), waits up to <paramref name="limit"/> (default
    /// <see cref="Limit"/>), and returns what it said. Past the limit the whole process tree is killed and a
    /// <see cref="TimeoutException"/> names <paramref name="what"/>.</summary>
    public static (string Output, string Error, int Exit) Run(ProcessStartInfo psi, string what, TimeSpan? limit = null)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        using var p = Process.Start(psi)!;
        var (output, error) = Pipes.ReadBoth(p, "test git");
        var wait = limit ?? Limit;
        if (!p.WaitForExit(wait))
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception) { }
            try { p.WaitForExit(10_000); } catch (Exception) { }
            throw new TimeoutException($"{what} was still running after {wait.TotalSeconds:0} s and was killed with its children");
        }
        p.WaitForExit(); // the pipes' last lines
        return (output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult(), p.ExitCode);
    }

    /// <summary>A git in <paramref name="cwd"/> with <paramref name="args"/>, bounded; the exit code and both streams.</summary>
    public static (string Output, string Error, int Exit) Git(string? cwd, IEnumerable<string> args, TimeSpan? limit = null, IEnumerable<string>? before = null)
    {
        var psi = new ProcessStartInfo("git") { CreateNoWindow = true };
        if (cwd is not null) psi.WorkingDirectory = cwd;
        foreach (var a in before ?? []) psi.ArgumentList.Add(a);
        var list = args.ToList();
        foreach (var a in list) psi.ArgumentList.Add(a);
        return Run(psi, "git " + string.Join(' ', list) + (cwd is null ? "" : $" (in {cwd})"), limit);
    }
}
