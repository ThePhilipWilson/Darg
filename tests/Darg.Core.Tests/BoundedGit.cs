#pragma warning disable RS0030, SEAM001 // contract test of a real process run with a time limit, which is the helper every real-process test uses
using System.Diagnostics;

namespace Darg.Core.Tests;

static class BoundedGit
{
    public static TimeSpan Limit = TimeSpan.FromMinutes(3);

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
        p.WaitForExit();
        return (output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult(), p.ExitCode);
    }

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
