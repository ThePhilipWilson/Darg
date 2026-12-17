namespace Darg.Core.Platform;

public static class FileNames
{
    static readonly char[] Invalid = ['"', '<', '>', '|', ':', '*', '?', '\\', '/'];

    public static string Safe(string s) => string.Concat(s.Select(c => c < ' ' || Invalid.Contains(c) ? '_' : c));
}
