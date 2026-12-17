namespace Darg.Core.Boards;

public static class LabelFilter
{
    public static bool Matches(IEnumerable<string> labels, IReadOnlyCollection<string> any, IReadOnlyCollection<string> all)
    {
        var have = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
        return all.All(have.Contains) && (any.Count == 0 || any.Any(have.Contains));
    }
}
