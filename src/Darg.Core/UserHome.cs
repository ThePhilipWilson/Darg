namespace Darg.Core.Platform;

/// <summary>The person's home folder, where Darg reads what other tools keep in ~/.claude: claude-code-timer's
/// timings, Claude settings, the user CLAUDE.md, claude-draw's install. Read through the <see cref="IEnvironment"/> it is
/// given, so the integration tests hand the app an empty folder and never read (or picture) the real one (WOR-0127, WOR-0509).</summary>
public static class UserHome
{
    /// <summary>The home folder: the environment's user profile.</summary>
    public static string Folder(IEnvironment env) => env.UserProfileFolder;

    /// <summary>~/.claude.</summary>
    public static string Claude(IEnvironment env) => Path.Combine(Folder(env), ".claude");

    /// <summary>Where Claude Code keeps its own state, conversations included (<c>projects/</c>): CLAUDE_CONFIG_DIR, as
    /// Claude Code reads it, else ~/.claude. The agents Darg starts inherit the variable, so this is where theirs go.</summary>
    public static string ClaudeConfig(IEnvironment env) =>
        env.Variable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Claude(env);
}
