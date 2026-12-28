#pragma warning disable RS0030, SEAM001 // contract test of the real git process every real-git test starts, which this helper configures
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Darg.Core.Tests;

static class FastGit
{
    public static readonly string[] Settings = ["[maintenance]", "\tauto = false", "[gc]", "\tauto = 0"];

    public static string? ConfigFile { get; private set; }

    [ModuleInitializer]
    internal static void Init()
    {
        try { RealGitFirst(); } catch (Exception) { }
        try { SystemConfig(); } catch (Exception) { }
    }

    static void RealGitFirst()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var entry in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = entry.Trim('"');
            if (!File.Exists(Path.Combine(dir, "git.exe"))) continue;
            if (!string.Equals(Path.GetFileName(dir.TrimEnd('\\', '/')), "cmd", StringComparison.OrdinalIgnoreCase)) return;
            var real = Path.GetFullPath(Path.Combine(dir, "..", "mingw64", "bin"));
            if (File.Exists(Path.Combine(real, "git.exe"))) Environment.SetEnvironmentVariable("PATH", real + ";" + path);
            return;
        }
    }

    static void SystemConfig()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GIT_CONFIG_SYSTEM"))) return;
        var lines = new List<string>();
        var (answered, system) = SystemFile();
        if (system is not null) lines.AddRange(["[include]", $"\tpath = {system.Replace('\\', '/')}"]);
        lines.AddRange(Settings);
        var text = string.Join("\n", lines) + "\n";
        var dir = Path.Combine(Path.GetTempPath(), "darg-tests-git");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "gitconfig");
        var keep = !answered && File.Exists(file);
        if (!keep && (!File.Exists(file) || File.ReadAllText(file) != text))
        {
            var temp = $"{file}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, text);
            try { File.Move(temp, file, overwrite: true); }
            catch (IOException) { File.Delete(temp); if (!File.Exists(file)) return; }
        }
        ConfigFile = file;
        Environment.SetEnvironmentVariable("GIT_CONFIG_SYSTEM", file);
    }

    internal static (bool Answered, string? File) SystemFile()
    {
        var r = GitRunner.Default.Read(Path.GetTempPath(), TimeSpan.FromSeconds(60), "config", "--system", "--list", "--show-origin");
        if (r.DidNotRun || r.Code == -1) return (false, null);
        var first = r.Output.Split('\n').FirstOrDefault() ?? "";
        if (!first.StartsWith("file:", StringComparison.Ordinal)) return (true, null);
        var tab = first.IndexOf('\t');
        var file = tab < 0 ? first[5..] : first[5..tab];
        return (true, File.Exists(file) ? file : null);
    }
}
