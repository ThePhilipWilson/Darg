namespace Darg.Core.Agents;

public static class MessageImages
{
    const string Open = "[image: ";

    static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

    public static bool IsImage(string? path) => path is not null && Kinds.Contains(Path.GetExtension(path));

    public static string Line(string path) => Open + path.Replace('\\', '/') + "]";

    public static string With(string text, IEnumerable<string> paths)
    {
        var lines = paths.Select(Line).ToList();
        if (lines.Count == 0) return text;
        var words = text.TrimEnd();
        return (words.Length == 0 ? "" : words + "\n\n") + string.Join("\n", lines);
    }

    public static IReadOnlyList<string> Named(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains(Open, StringComparison.Ordinal)) return [];
        var found = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(Open, StringComparison.Ordinal) || !line.EndsWith(']')) continue;
            var path = line[Open.Length..^1].Trim();
            if (IsImage(path) && !found.Contains(path, StringComparer.OrdinalIgnoreCase)) found.Add(path);
        }
        return found;
    }

    public static IReadOnlyList<string> In(string? text, IFileStore files) => Named(text).Where(p =>
    {
        try { return files.Exists(p); } catch (Exception) { return false; }
    }).ToList();

    public static string Words(string text)
    {
        if (!text.Contains(Open, StringComparison.Ordinal)) return text;
        var named = Named(text);
        var kept = text.Split('\n').Where(raw =>
        {
            var line = raw.Trim();
            return !(line.StartsWith(Open, StringComparison.Ordinal) && line.EndsWith(']')
                     && named.Contains(line[Open.Length..^1].Trim(), StringComparer.OrdinalIgnoreCase));
        });
        return string.Join("\n", kept).TrimEnd();
    }

    public static string PastedPath(string? storeFolder, string agentId, string fallback, DateTime now, IFileStore files)
    {
        var folder = storeFolder is null ? fallback : AgentStore.PicturesFolder(storeFolder, agentId);
        files.CreateDirectory(folder);
        var name = $"pasted-{now:yyyyMMdd-HHmmss-fff}";
        var path = Path.Combine(folder, name + ".png");
        for (var n = 2; files.Exists(path); n++) path = Path.Combine(folder, $"{name}-{n}.png");
        return path.Replace('\\', '/');
    }
}
