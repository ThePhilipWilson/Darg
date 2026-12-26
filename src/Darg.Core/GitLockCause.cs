namespace Darg.Core.Sync;

public static class GitLockCause
{
    public const string Held = "git couldn't delete its lock file because another program (a virus scanner, an indexer, an editor) held it open";

    public const string Prompt = "Git for Windows asked 'Unlink of file failed. Should I try again?' and nothing answered";

    public static string DeleteFailed(string lockFile, string why) =>
        $"Darg ended a git that took too long, then couldn't delete {lockFile}: {why}";

    public static string? FromGitSaid(string said)
    {
        if (string.IsNullOrEmpty(said)) return null;
        if (said.Contains("Should I try again", StringComparison.OrdinalIgnoreCase)
            || said.Contains("Unlink of file", StringComparison.OrdinalIgnoreCase))
            return Prompt;
        if (said.Contains("unable to unlink", StringComparison.OrdinalIgnoreCase)
            || said.Contains("could not unlink", StringComparison.OrdinalIgnoreCase)
            || said.Contains("unable to delete", StringComparison.OrdinalIgnoreCase))
            return Held;
        return null;
    }
}
