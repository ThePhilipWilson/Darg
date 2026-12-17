using System.Globalization;
using System.Text;

namespace Darg.Core.Platform;

public sealed record LiveCopy(string Tree, string Branch, string Script, int? Host)
{
    public const string TreeVar = "DARG_LIVE_TREE", BranchVar = "DARG_LIVE_BRANCH", ScriptVar = "DARG_LIVE_SCRIPT", HostVar = "DARG_LIVE_HOST";

    public static LiveCopy? FromEnvironment(IEnvironment environment) => From(environment.Variable);

    public static LiveCopy? From(Func<string, string?> env)
    {
        var tree = env(TreeVar); var branch = env(BranchVar); var script = env(ScriptVar);
        if (string.IsNullOrWhiteSpace(tree) || string.IsNullOrWhiteSpace(branch) || string.IsNullOrWhiteSpace(script)) return null;
        return new LiveCopy(tree.Trim(), branch.Trim(), script.Trim(), int.TryParse(env(HostVar), out var host) ? host : null);
    }

    public int? Behind()
    {
        var (code, output) = Git(Tree, "rev-list", "--count", $"HEAD..{Branch}");
        return code == 0 && int.TryParse(output.Trim(), out var n) ? n : null;
    }

    public string? PullIn()
    {
        var (code, dirty) = Git(Tree, "status", "--porcelain", "--untracked-files=no");
        if (code != 0) return $"git couldn't read {Tree}: {dirty.Trim()}";
        if (dirty.Trim().Length > 0)
            return $"{Tree} has edits of its own, so pulling in could lose them. Commit or discard them there first:\n{dirty.TrimEnd()}";
        var (c, output) = Git(Tree, "checkout", "--detach", Branch);
        return c == 0 ? null : $"git checkout --detach {Branch} failed: {output.Trim()}";
    }

    public string HelperScript(int pid)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"try {{ Wait-Process -Id {pid} -Timeout 120 -ErrorAction Stop }} catch {{ }}");
        if (Host is { } host) sb.AppendLine(CultureInfo.InvariantCulture, $"try {{ Wait-Process -Id {host} -Timeout 60 -ErrorAction Stop }} catch {{ }}");
        foreach (var v in new[] { TreeVar, BranchVar, ScriptVar, HostVar, "DOTNET_WATCH", "DOTNET_WATCH_ITERATION", "DOTNET_MODIFIABLE_ASSEMBLIES", "DARG_AGENT", "DARG_AGENT_CWD", "DARG_ADD_FOLDER" })
            sb.AppendLine(CultureInfo.InvariantCulture, $"Remove-Item -LiteralPath 'Env:{v}' -ErrorAction SilentlyContinue");
        var window = OperatingSystem.IsWindows() ? " -WindowStyle Normal" : "";
        var pwsh = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        sb.AppendLine(CultureInfo.InvariantCulture, $"Start-Process -FilePath {Q(pwsh)} -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', {Q("\"" + Script + "\"")}, '-Branch', {Q(Branch)}, '-Tree', {Q("\"" + Tree + "\"")}){window}");
        return sb.ToString();
    }

    static (int Code, string Output) Git(string root, params string[] args)
    {
        var r = GitRunner.Default.Run(root, args);
        return (r.Code, r.Code == -1 ? r.Error : r.Output + r.Error);
    }
}
