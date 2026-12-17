using System.Text.RegularExpressions;

namespace Darg.Core.Platform;

public static class ImagePaths
{
    static readonly string Ext = @"\.(?:png|jpe?g|webp|gif|bmp)";
    static readonly Regex Path = new(
        @"(?:[A-Za-z]:(?:\\\\|\\|/)|/|\.{0,2}[\\/]|\b)[^\s""'<>|*?\r\n,;()\[\]{}]*?" + Ext + @"\b",
        RegexOptions.IgnoreCase);

    public static List<string> Find(string text, string? cwd, IFileStore files, int max = 12)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Path.Matches(text))
        {
            var p = m.Value.Replace(@"\\", @"\").Trim();
            string full;
            try { full = System.IO.Path.IsPathRooted(p) ? p : cwd is null ? p : System.IO.Path.GetFullPath(System.IO.Path.Combine(cwd, p)); }
            catch (ArgumentException) { continue; }
            if (!files.Exists(full) || !seen.Add(System.IO.Path.GetFullPath(full))) continue;
            found.Add(full);
            if (found.Count == max) break;
        }
        return found;
    }
}
