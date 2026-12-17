using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public static class CardLinks
{
    public const string Scheme = "card:";

    public static string For(string id) => $"[{id}]({Scheme}{id})";

    public static string? IdOf(string? link)
    {
        if (link is null || !link.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var id = link[Scheme.Length..].Trim().TrimStart('/').Trim('<', '>', ' ');
        return CardId.IsMatch(id) ? id : null;
    }

    static readonly Regex CardId = new(@"^[A-Z][A-Z0-9]*-\d+$");
    static readonly Regex BareId = new(@"(?<![\w-])(?<prefix>[A-Z][A-Z0-9]*)-\d+(?![\w-])");

    public static IReadOnlyList<Span> Link(IReadOnlyList<Span> spans, Func<string, bool> isPrefix)
    {
        List<Span>? result = null;
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            if (s.Code || s.Link is not null || !s.Text.Contains('-'))
            {
                result?.Add(s);
                continue;
            }
            var at = 0;
            foreach (Match m in BareId.Matches(s.Text))
            {
                if (!isPrefix(m.Groups["prefix"].Value)) continue;
                result ??= [.. spans.Take(i)];
                if (m.Index > at) result.Add(s with { Text = s.Text[at..m.Index] });
                result.Add(s with { Text = m.Value, Link = Scheme + m.Value });
                at = m.Index + m.Length;
            }
            if (result is null) continue;
            if (at < s.Text.Length) result.Add(at == 0 ? s : s with { Text = s.Text[at..] });
        }
        return result ?? spans;
    }

    public static HashSet<string> Prefixes(IEnumerable<string?> boardsFolders, IFileStore files)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in boardsFolders)
            foreach (var board in BoardStore.List(files, folder))
            {
                try
                {
                    var json = JsonNode.Parse(files.ReadAllText(Path.Combine(folder!, board, "board.json")));
                    set.Add((string?)json?["prefix"] is { Length: > 0 } p ? p : "T");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
            }
        return set;
    }
}
