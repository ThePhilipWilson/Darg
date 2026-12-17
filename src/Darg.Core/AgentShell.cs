namespace Darg.Core.Agents;

public static class AgentShell
{
    public static bool PowerShellOnly => OperatingSystem.IsWindows();

    public static IReadOnlyList<string> Args => PowerShellOnly ? ["--disallowedTools", "Bash"] : [];

    public static IReadOnlyDictionary<string, string> Env => PowerShellOnly
        ? new Dictionary<string, string> { ["CLAUDE_CODE_USE_POWERSHELL_TOOL"] = "1" }
        : new Dictionary<string, string>();

    public static string Briefing => PowerShellOnly ? Tools + " " + PowerShell : Tools;

    public const string Tools =
        "Search file contents with the Grep tool, find files with Glob and read them with Read (offset and limit for part of a file), " +
        "never with grep, find, cat, head or tail in a shell.";

    public const string PowerShell =
        "There is no Bash tool here: run commands with the PowerShell tool. Filter output inside PowerShell " +
        "(Select-String, Select-Object -First or -Last, Where-Object) rather than piping it into grep, head, tail or another program, " +
        "and run bash only for a script that needs it. For a long job use run_in_background and read its output file when told it ended, " +
        "rather than watching a log.";
}
