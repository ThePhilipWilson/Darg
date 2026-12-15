using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

/// <summary>How much a card's tile shows (WOR-0257), from how wide the tile is: a narrow column's tiles drop the
/// extras, a wide one's add the description's first lines.</summary>
public enum TileDetail { Compact, Normal, Full }

/// <summary>A board column's width, dragged by its right edge (WOR-0257), kept per project beside its column sorts (not
/// in board.json, which a third-party board app reads): one line per column, <c>board/listId&lt;TAB&gt;width</c>. A column
/// with no line is <see cref="Default"/> wide.</summary>
public static class ColumnWidths
{
    /// <summary>A column's width until it is dragged; double-clicking its edge puts it back.</summary>
    public const double Default = 290;
    /// <summary>The narrowest a column drags to: a compact tile's id, star, buttons and title still fit.</summary>
    public const double Min = 180;
    public const double Max = 720;

    /// <summary>A tile narrower than this is compact: id, star, title and its agent's state, its buttons as icons.</summary>
    public const double CompactBelow = 200;
    /// <summary>A tile this wide or wider is full: its description's first lines and how long it has been in its column too.</summary>
    public const double FullFrom = 380;

    public static double Clamp(double width) => double.IsNaN(width) ? Default : Math.Round(Math.Clamp(width, Min, Max));

    /// <summary>What a tile this wide shows. A tile not laid out yet (0 wide) shows the usual.</summary>
    public static TileDetail DetailFor(double tileWidth) =>
        tileWidth <= 0 || double.IsNaN(tileWidth) ? TileDetail.Normal
        : tileWidth < CompactBelow ? TileDetail.Compact
        : tileWidth >= FullFrom ? TileDetail.Full
        : TileDetail.Normal;

    public static string FileFor(string projectId, string instanceFolder) =>
        Path.Combine(Path.GetDirectoryName(ColumnSorts.FileFor(projectId, instanceFolder))!, "column-widths");

    public static Dictionary<string, double> Load(string projectId, IFileStore files, string instanceFolder)
    {
        var all = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var file = FileFor(projectId, instanceFolder);
            if (!files.Exists(file)) return all;
            foreach (var line in files.ReadAllLines(file))
            {
                var tab = line.LastIndexOf('\t');
                if (tab > 0 && double.TryParse(line[(tab + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0)
                    all[line[..tab].Trim()] = Clamp(w);
            }
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
        return all;
    }

    public static void Save(string projectId, IReadOnlyDictionary<string, double> widths, IFileStore files, string instanceFolder)
    {
        try
        {
            var file = FileFor(projectId, instanceFolder);
            files.WriteAllLines(file, widths.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => $"{p.Key}\t{Clamp(p.Value).ToString(CultureInfo.InvariantCulture)}"));
        }
        catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException) { }
    }
}

/// <summary>What a full tile shows of a card (WOR-0257): its description as plain prose, and how long it has sat in its column.</summary>
public static class TileText
{
    static readonly Regex Image = new(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    static readonly Regex Link = new(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    static readonly Regex Marks = new(@"\*\*|__|`", RegexOptions.Compiled);
    static readonly Regex LineStart = new(@"^\s*(#{1,6}\s+|[-*+]\s+(\[[ xX]\]\s+)?|\d+[.)]\s+|>\s?)", RegexOptions.Compiled);

    /// <summary>The description with its markdown marks taken off (headings, list markers, bold, code ticks, links to their
    /// text, pictures gone) and its lines joined, cut at <paramref name="max"/> characters on a word with an ellipsis.</summary>
    public static string Excerpt(string? description, int max = 320)
    {
        if (string.IsNullOrWhiteSpace(description)) return "";
        var lines = description.Replace("\r", "").Split('\n')
            .Select(l => LineStart.Replace(Marks.Replace(Link.Replace(Image.Replace(l, ""), "$1"), ""), "").Trim())
            .Where(l => l.Length > 0);
        var text = Regex.Replace(string.Join(" ", lines), @"\s+", " ").Trim();
        if (text.Length <= max) return text;
        var cut = text.LastIndexOf(' ', Math.Max(0, max - 1));
        return (cut > max / 2 ? text[..cut] : text[..max]).TrimEnd(' ', ',', ';', ':', '.') + "…";
    }

    /// <summary>"in this column 3 days", from when it entered its column (or was made); empty when neither is known.</summary>
    public static string InColumn(DateTime? since, DateTime now)
    {
        if (since is not { } s) return "";
        var days = (int)Math.Floor((now.Date - s.Date).TotalDays);
        return days <= 0 ? "in this column since today" : days == 1 ? "in this column 1 day" : $"in this column {days} days";
    }
}
