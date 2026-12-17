using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Sync;

public static class MineCopy
{
    public const string Mark = ".mine";

    static readonly Regex Tail = new(@"\.mine(\.\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Is(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0) return false;
        return Tail.IsMatch(Path.GetFileNameWithoutExtension(name)) || Tail.IsMatch(name);
    }

    public static string For(string path, int n = 1)
    {
        var ext = Path.GetExtension(path);
        return path[..^ext.Length] + Mark + (n > 1 ? "." + n.ToString(CultureInfo.InvariantCulture) : "") + ext;
    }

    public static string OutOfTheWay(string name)
    {
        while (Tail.Match(name) is { Success: true } m)
            name = name[..m.Index].TrimEnd(' ', '.') + " mine" + (m.Groups[1].Success ? " " + m.Groups[1].Value[1..] : "");
        return name;
    }
}
