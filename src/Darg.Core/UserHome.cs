namespace Darg.Core.Platform;

public static class UserHome
{
    public static string Folder(IEnvironment env) => env.UserProfileFolder;

    public static string Claude(IEnvironment env) => Path.Combine(Folder(env), ".claude");

    public static string ClaudeConfig(IEnvironment env) =>
        env.Variable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Claude(env);
}
