namespace Darg.Core.Sync;

public enum DiffKind { Same, Changed, LeftOnly, RightOnly }

public sealed record DiffRow(DiffKind Kind, string? Left, string? Right);

public static class LineDiff
{
    public const long MaxCells = 4_000_000;

    public static IReadOnlyList<string> Lines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    public static List<DiffRow> Rows(string? left, string? right) => Rows(Lines(left), Lines(right));

    public static List<DiffRow> Rows(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var rows = new List<DiffRow>();
        var start = 0;
        while (start < a.Count && start < b.Count && a[start] == b[start]) start++;
        var end = 0;
        while (end < a.Count - start && end < b.Count - start && a[a.Count - 1 - end] == b[b.Count - 1 - end]) end++;
        for (var i = 0; i < start; i++) rows.Add(new DiffRow(DiffKind.Same, a[i], b[i]));

        var am = a.Skip(start).Take(a.Count - start - end).ToList();
        var bm = b.Skip(start).Take(b.Count - start - end).ToList();
        if ((long)am.Count * bm.Count > MaxCells) Pair(rows, am, bm);
        else Middle(rows, am, bm);

        for (var i = end; i > 0; i--) rows.Add(new DiffRow(DiffKind.Same, a[a.Count - i], b[b.Count - i]));
        return rows;
    }

    static void Middle(List<DiffRow> rows, List<string> a, List<string> b)
    {
        var n = a.Count;
        var m = b.Count;
        var len = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                len[i, j] = a[i] == b[j] ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);

        var (x, y) = (0, 0);
        var left = new List<string>();
        var right = new List<string>();
        while (x < n || y < m)
        {
            if (x < n && y < m && a[x] == b[y])
            {
                Pair(rows, left, right);
                rows.Add(new DiffRow(DiffKind.Same, a[x], b[y]));
                x++; y++;
            }
            else if (y >= m || (x < n && len[x + 1, y] >= len[x, y + 1])) left.Add(a[x++]);
            else right.Add(b[y++]);
        }
        Pair(rows, left, right);
    }

    static void Pair(List<DiffRow> rows, List<string> left, List<string> right)
    {
        var both = Math.Min(left.Count, right.Count);
        for (var i = 0; i < both; i++) rows.Add(new DiffRow(DiffKind.Changed, left[i], right[i]));
        for (var i = both; i < left.Count; i++) rows.Add(new DiffRow(DiffKind.LeftOnly, left[i], null));
        for (var i = both; i < right.Count; i++) rows.Add(new DiffRow(DiffKind.RightOnly, null, right[i]));
        left.Clear();
        right.Clear();
    }
}
