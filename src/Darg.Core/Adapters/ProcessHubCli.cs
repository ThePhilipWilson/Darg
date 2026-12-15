using System.Diagnostics;
using System.Text;

namespace Darg.Core.Git.Adapters;

/// <summary>The real <see cref="IHubCli"/>: starts the program. <c>gh</c> is replaced by <c>GH_PATH</c> when that is set
/// (the integration tests' fake program), or by the path this adapter was made with, given <c>env</c> too.</summary>
public sealed class ProcessHubCli : IHubCli
{
    /// <summary>The one the app uses.</summary>
    public static readonly ProcessHubCli Real = new();

    readonly string? _gh;
    readonly IReadOnlyDictionary<string, string> _env;

    public ProcessHubCli() : this(null, null) { }

    /// <param name="ghPath">Run this in place of <c>gh</c>.</param>
    /// <param name="env">Given to every <c>gh</c> call it makes.</param>
    public ProcessHubCli(string? ghPath, IReadOnlyDictionary<string, string>? env)
    {
        _gh = ghPath;
        _env = env ?? new Dictionary<string, string>();
    }

    public (int Code, string Output) Run(HubCall call)
    {
        var exe = call.Exe;
        var isGh = exe == "gh";
        if (isGh && _gh is not null) exe = _gh;
        else if (isGh && Environment.GetEnvironmentVariable("GH_PATH") is { Length: > 0 } fake) exe = fake;
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (call.Cwd is not null) psi.WorkingDirectory = call.Cwd;
        foreach (var a in call.Args) psi.ArgumentList.Add(a);
        if (call.Token is not null) psi.Environment["GH_TOKEN"] = call.Token;
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        if (isGh && _gh is not null) foreach (var (k, v) in _env) psi.Environment[k] = v;
        if (call.Env is not null) foreach (var (k, v) in call.Env) psi.Environment[k] = v;
        try
        {
            using var p = Process.Start(psi)!;
            var (output, err) = Pipes.ReadBoth(p, call.Exe); // WOR-0331: on threads of their own, not the pool's
            if (!p.WaitForExit(call.Limit)) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return (-1, "timed out"); }
            return (p.ExitCode, p.ExitCode == 0 ? output.Result : err.Result + output.Result);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, $"{exe} isn't installed or isn't on PATH."); }
    }
}

/// <summary>The real gh seam, for the composition root and the defaults of what takes one (WOR-0508): no feature names the adapter.</summary>
public static class HubClis
{
    public static readonly IHubCli Real = ProcessHubCli.Real;
}
