using System.Diagnostics;
using System.Text;

namespace Darg.Core.Projects;

public sealed record ShellInfo(string Name, string Path, IReadOnlyList<string> Args)
{
    public IReadOnlyList<string> RunArgs(string command)
    {
        var exe = System.IO.Path.GetFileNameWithoutExtension(Path.Replace('\\', '/')).ToLowerInvariant();
        return exe switch
        {
            "pwsh" or "powershell" => ["-NoLogo", "-NoExit", "-Command", command],
            "cmd" => ["/K", command],
            "wsl" => [.. Args, "--", "bash", "-c", command + "; exec bash -l"],
            _ => [.. Args.Where(a => a != "-i"), "-c", command + "; exec " + exe + (Args.Contains("--login") ? " --login" : "") + " -i"],
        };
    }
}

public static class Shells
{
    public static ShellInfo Pick(IReadOnlyList<ShellInfo> available, string? name) =>
        available.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) ?? available[0];

    public static IReadOnlyList<ShellInfo> Detect(IProcessStarter starter, IFileStore files, IEnvironment env) => OperatingSystem.IsWindows() ? Windows(starter, files, env) : Unix(files, env);

    static List<ShellInfo> Windows(IProcessStarter starter, IFileStore files, IEnvironment env)
    {
        var list = new List<ShellInfo>();
        var pf = env.ProgramFilesFolder;
        var sys = Environment.SystemDirectory;
        if ((Existing(files, System.IO.Path.Combine(pf, "PowerShell", "7", "pwsh.exe")) ?? OnPath(files, env, "pwsh.exe")) is { } pwsh)
            list.Add(new("PowerShell", pwsh, ["-NoLogo"]));
        if (Existing(files, System.IO.Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe")) is { } ps)
            list.Add(new("Windows PowerShell", ps, ["-NoLogo"]));
        if (GitBash(files, env, pf) is { } bash) list.Add(new("Git Bash", bash, ["--login", "-i"]));
        list.Add(new("Command Prompt", Existing(files, System.IO.Path.Combine(sys, "cmd.exe")) ?? "cmd.exe", []));
        if (Existing(files, System.IO.Path.Combine(sys, "wsl.exe")) is { } wsl)
            foreach (var d in WslDistros(starter, wsl)) list.Add(new($"{d} (WSL)", wsl, ["-d", d]));
        return list;
    }

    static string? GitBash(IFileStore files, IEnvironment env, string programFiles)
    {
        var roots = new List<string>();
        if (OnPath(files, env, "git.exe") is { } git && System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(git)) is { } root) roots.Add(root);
        roots.Add(System.IO.Path.Combine(programFiles, "Git"));
        roots.Add(System.IO.Path.Combine(env.LocalAppDataFolder, "Programs", "Git"));
        return roots.Select(r => Existing(files, System.IO.Path.Combine(r, "bin", "bash.exe"))).FirstOrDefault(p => p is not null);
    }

    static IEnumerable<string> WslDistros(IProcessStarter starter, string wsl)
    {
        try
        {
            using var p = starter.Start(new ProcessSpec(wsl, ["--list", "--quiet"], OutputEncoding: Encoding.Unicode));
            var output = Pipes.ReadToEnd(p.Output, "wsl");
            if (!p.WaitForExit(3000)) { p.Kill(entireTree: false); return []; }
            return ParseWslList(output.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return []; }
    }

    public static List<string> ParseWslList(string output) =>
        output.Replace("\0", "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(d => !d.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
            .ToList();

    static List<ShellInfo> Unix(IFileStore files, IEnvironment env)
    {
        var paths = new List<string>();
        if (env.Variable("SHELL") is { Length: > 0 } login) paths.Add(login);
        try
        {
            if (files.Exists("/etc/shells"))
                paths.AddRange(files.ReadAllLines("/etc/shells").Select(l => l.Trim()).Where(l => l.StartsWith('/')));
        }
        catch (IOException) { }
        if (paths.Count == 0) paths.Add("/bin/zsh");
        return ParseUnixShells(paths, files.Exists).Select(p => new ShellInfo(System.IO.Path.GetFileName(p), p, ["-l"])).ToList();
    }

    public static List<string> ParseUnixShells(IEnumerable<string> paths, Func<string, bool> exists)
    {
        string[] never = ["nologin", "false"], plain = ["sh", "dash"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var all = paths.Where(p => !never.Contains(System.IO.Path.GetFileName(p)) && exists(p) && seen.Add(System.IO.Path.GetFileName(p))).ToList();
        var interactive = all.Where(p => !plain.Contains(System.IO.Path.GetFileName(p))).ToList();
        return interactive.Count > 0 ? interactive : all;
    }

    static string? Existing(IFileStore files, string path) => files.Exists(path) ? path : null;

    static string? OnPath(IFileStore files, IEnvironment env, string exe) =>
        (env.Variable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => { try { return System.IO.Path.Combine(d.Trim('"'), exe); } catch (ArgumentException) { return null; } })
            .FirstOrDefault(p => p is not null && files.Exists(p));
}
