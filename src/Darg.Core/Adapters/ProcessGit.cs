using System.Diagnostics;
using System.Text;

namespace Darg.Core.Git.Adapters;

/// <summary>The real <see cref="IGit"/> (WOR-0490): the only code that starts a git process. Paths come back unquoted
/// (<c>core.quotepath=off</c>), both streams are read as they come so a big one can't block the other, git never stops to
/// ask for a password (<c>GIT_TERMINAL_PROMPT=0</c>), and a call past its time is killed with what it started.</summary>
public sealed class ProcessGit : IGit
{
    public static readonly ProcessGit Shared = new();

    public GitOutput Run(string dir, IReadOnlyList<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off");
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi)!;
            GitRunner.Processes?.Add((p.Id, p.StartTime, [.. args]));
            using var buffer = new MemoryStream();
            var copy = Pipes.CopyTo(p.StandardOutput.BaseStream, buffer, "git out"); // WOR-0331: on threads of their own, not the pool's
            var error = Pipes.ReadToEnd(p.StandardError, "git err");
            try
            {
                if (input is not null) p.StandardInput.Write(input);
                p.StandardInput.Close();
            }
            catch (IOException) { } // git ended without reading it; its exit code says why
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                p.WaitForExit(TimeSpan.FromSeconds(10));
                return new GitOutput(-1, [], $"git {string.Join(' ', args)} took over {Describe(timeout)}", TimedOut: true);
            }
            p.WaitForExit(); // the streams' last lines
            copy.Wait();
            return new GitOutput(p.ExitCode, buffer.ToArray(), error.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new GitOutput(-1, [], e.Message); // no git on PATH, or a folder that isn't there
        }
    }

    static string Describe(TimeSpan t) =>
        t.TotalSeconds < 120 ? $"{t.TotalSeconds:0} seconds" : $"{t.TotalMinutes:0} minutes";
}
