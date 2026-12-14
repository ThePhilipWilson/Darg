using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Darg.Core.Tests;

/// <summary>Cheaper git calls for the whole test process (WOR-0356), the unit and integration tests alike (linked into
/// both), set as the assembly loads so every way of running the tests gets it. Measured with GIT_TRACE2 on a sync test:
/// each git call was ~45 ms of git and ~100 ms start to start, and every commit, fetch and push started one more git
/// (<c>maintenance run --auto</c>). Two changes, neither altering what git does with a repo:
/// <list type="bullet">
/// <item>On Windows, git on PATH is usually Git for Windows' <c>cmd\git.exe</c>, a launcher that starts
/// <c>mingw64\bin\git.exe</c>: two processes a call. That folder goes first on PATH, so tests and the app under test
/// start git itself.</item>
/// <item><c>GIT_CONFIG_SYSTEM</c> names a file that includes the real system config and adds <c>maintenance.auto false</c>
/// and <c>gc.auto 0</c>. The system file, not <c>GIT_CONFIG_COUNT</c>, since tests set and clear that one for
/// <c>insteadOf</c>. Kept as one file per machine in temp (its text is the same for every run), written only when it
/// differs.</item>
/// </list></summary>
static class FastGit
{
    public static readonly string[] Settings = ["[maintenance]", "\tauto = false", "[gc]", "\tauto = 0"];

    /// <summary>The config file <c>GIT_CONFIG_SYSTEM</c> names, once set.</summary>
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
        // WOR-0395: a git that gave no answer (Windows couldn't start it, or it ran past its time on a loaded machine)
        // says nothing about the system config, so the file every run on the machine shares isn't written without its
        // include: it stays as an earlier run wrote it
        var keep = !answered && File.Exists(file);
        if (!keep && (!File.Exists(file) || File.ReadAllText(file) != text))
        {
            var temp = $"{file}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, text);
            try { File.Move(temp, file, overwrite: true); }
            catch (IOException) { File.Delete(temp); if (!File.Exists(file)) return; } // another run wrote it meanwhile
        }
        ConfigFile = file;
        Environment.SetEnvironmentVariable("GIT_CONFIG_SYSTEM", file);
    }

    /// <summary>The system config git reads now (its first <c>--show-origin</c> line), null when there is none; and
    /// whether git answered at all. Run through <see cref="GitRunner"/>, which runs again a git Windows couldn't start
    /// (WOR-0395).</summary>
    internal static (bool Answered, string? File) SystemFile()
    {
        var r = GitRunner.Default.Read(Path.GetTempPath(), TimeSpan.FromSeconds(60), "config", "--system", "--list", "--show-origin");
        // -1: no git to start (DidNotRun: ran past its time, or Windows couldn't start it)
        if (r.DidNotRun || r.Code == -1) return (false, null);
        var first = r.Output.Split('\n').FirstOrDefault() ?? "";
        if (!first.StartsWith("file:", StringComparison.Ordinal)) return (true, null);
        var tab = first.IndexOf('\t');
        var file = tab < 0 ? first[5..] : first[5..tab];
        return (true, File.Exists(file) ? file : null);
    }
}
