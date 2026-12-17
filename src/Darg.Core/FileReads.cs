namespace Darg.Core.Platform;

public static class FileReads
{
    public static event Action<string, string>? Reading;

    public static void Note(string what, string folder) => Reading?.Invoke(what, folder);
}
