namespace Darg.Core.Agents;

/// <summary>Pictures sent with a message to an agent (WOR-0400): pasted, picked or dropped into its send box. Each is
/// named in the message's text on a line of its own, <c>[image: path]</c>, so the message carries them wherever it goes
/// (held while a model is picked or a conversation is brought in, a resume, a saved transcript) and the agent knows the
/// file; as the message is written to the session, every such line whose file is a picture here is also sent as an image
/// block (<see cref="AgentSession.Send"/>), which is what lets the agent see it.</summary>
public static class MessageImages
{
    const string Open = "[image: ";

    /// <summary>The kinds Claude takes as an image block.</summary>
    static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

    /// <summary>A picture Claude can be sent, by its extension.</summary>
    public static bool IsImage(string? path) => path is not null && Kinds.Contains(Path.GetExtension(path));

    /// <summary>The line naming <paramref name="path"/> in a message.</summary>
    public static string Line(string path) => Open + path.Replace('\\', '/') + "]";

    /// <summary>What is sent: the words typed, then a line per picture.</summary>
    public static string With(string text, IEnumerable<string> paths)
    {
        var lines = paths.Select(Line).ToList();
        if (lines.Count == 0) return text;
        var words = text.TrimEnd();
        return (words.Length == 0 ? "" : words + "\n\n") + string.Join("\n", lines);
    }

    /// <summary>Every picture a message names on a line of its own, in order, once each, whether it is here or not.</summary>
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

    /// <summary>The pictures a message names that are on this machine: those it is sent with.</summary>
    public static IReadOnlyList<string> In(string? text, IFileStore? files = null) => Named(text).Where(p =>
    {
        try { return (files ?? DiskFileStore.Instance).Exists(p); } catch (Exception) { return false; }
    }).ToList();

    /// <summary>The words of a message without its picture lines, for showing beside the thumbnails.</summary>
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

    /// <summary>Where a pasted picture is written: the agent's own <c>previews/</c> folder, so it goes with the agent
    /// (AGE-0004), else <paramref name="fallback"/>.</summary>
    public static string PastedPath(string? storeFolder, string agentId, string fallback, DateTime now, IFileStore? files = null)
    {
        files ??= DiskFileStore.Instance;
        var folder = storeFolder is null ? fallback : AgentStore.PicturesFolder(storeFolder, agentId);
        files.CreateDirectory(folder);
        var name = $"pasted-{now:yyyyMMdd-HHmmss-fff}";
        var path = Path.Combine(folder, name + ".png");
        for (var n = 2; files.Exists(path); n++) path = Path.Combine(folder, $"{name}-{n}.png");
        return path.Replace('\\', '/');
    }
}
