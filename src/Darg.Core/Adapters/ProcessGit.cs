using System.Diagnostics;
using System.Text;

namespace Darg.Core.Git.Adapters;

public sealed class ProcessGit(Action<int, DateTime, IReadOnlyList<string>>? started = null) : IGit
{
    public static readonly ProcessGit Shared = new();

    public bool IsRepo(string root) => Directory.Exists(Path.Combine(root, ".git")) || File.Exists(Path.Combine(root, ".git"));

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
        using var timed = TimingLedger.Shared.Time("git " + (args.FirstOrDefault(a => !a.StartsWith('-')) ?? "?"));
        try
        {
            using var p = Process.Start(psi)!;
            started?.Invoke(p.Id, p.StartTime, args);
            var copy = Pipes.ReadBytes(p.StandardOutput.BaseStream, "git out");
            var error = Pipes.ReadToEnd(p.StandardError, "git err");
            try
            {
                if (input is not null) p.StandardInput.Write(input);
                p.StandardInput.Close();
            }
            catch (IOException) { }
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                p.WaitForExit(TimeSpan.FromSeconds(10));
                return new GitOutput(-1, [], $"git {string.Join(' ', args)} took over {Describe(timeout)}", TimedOut: true);
            }
            p.WaitForExit();
            copy.Wait();
            return new GitOutput(p.ExitCode, copy.Result, error.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new GitOutput(-1, [], e.Message);
        }
    }

    static string Describe(TimeSpan t) =>
        t.TotalSeconds < 120 ? $"{t.TotalSeconds:0} seconds" : $"{t.TotalMinutes:0} minutes";
}
