namespace Darg.Core.Agents;

/// <summary>Which shell an agent gets, so it has no reason to start bash, grep, head or tail (WOR-0313, after WOR-0312
/// named the causes). On Windows Claude Code's Bash tool runs every command as three bash processes (Git's
/// <c>bin\bash.exe</c> launcher, <c>usr\bin\bash.exe</c>, and a forked bash per pipeline stage) plus a conhost, and an
/// agent's habit of piping test output through <c>grep</c> and <c>head</c>, or watching a log with the Monitor tool's
/// <c>tail -f | grep</c>, adds a program per stage that Git Bash leaves with no parent. So on Windows an agent starts
/// with Bash denied and the PowerShell tool on: a command is one pwsh (already <c>-NoProfile</c>, under Claude Code's
/// cmd launcher, which owns the one conhost), and filtering stays inside it. The Monitor tool goes with Bash (Claude
/// Code builds it on Bash); a long job runs with run_in_background and its output file is read instead. Mac and Linux
/// keep Bash. Measured in <c>docs/agent-cost.md</c> with <c>tools/perf/agent-cost.ps1 -Variants bash,darg</c>, whose
/// <c>Darg</c> class repeats <see cref="Args"/> and <see cref="Env"/>: change both together.</summary>
public static class AgentShell
{
    /// <summary>Whether agents here get PowerShell in place of Bash.</summary>
    public static bool PowerShellOnly => OperatingSystem.IsWindows();

    /// <summary>Arguments to add to claude's command line. Each starts with <c>--</c> after it, so the variadic
    /// <c>--disallowedTools</c> takes Bash alone.</summary>
    public static IReadOnlyList<string> Args => PowerShellOnly ? ["--disallowedTools", "Bash"] : [];

    /// <summary>Environment to set for claude: denying Bash also turns the PowerShell tool off unless this says on
    /// (Claude Code 2.1.326), and it wins over a person's own 0, or the agent would have no shell at all.</summary>
    public static IReadOnlyDictionary<string, string> Env => PowerShellOnly
        ? new Dictionary<string, string> { ["CLAUDE_CODE_USE_POWERSHELL_TOOL"] = "1" }
        : new Dictionary<string, string>();

    /// <summary>For every agent's briefing (the project agents' system prompt and Fettle's). Free of the characters a
    /// shell might take as syntax (angle brackets, double quotes, ampersands, pipes): it goes on a command line.</summary>
    public static string Briefing => PowerShellOnly ? Tools + " " + PowerShell : Tools;

    /// <summary>The dedicated tools in place of shell programs, on every OS.</summary>
    public const string Tools =
        "Search file contents with the Grep tool, find files with Glob and read them with Read (offset and limit for part of a file), " +
        "never with grep, find, cat, head or tail in a shell.";

    /// <summary>Windows: what to do without Bash.</summary>
    public const string PowerShell =
        "There is no Bash tool here: run commands with the PowerShell tool. Filter output inside PowerShell " +
        "(Select-String, Select-Object -First or -Last, Where-Object) rather than piping it into grep, head, tail or another program, " +
        "and run bash only for a script that needs it. For a long job use run_in_background and read its output file when told it ended, " +
        "rather than watching a log.";
}
