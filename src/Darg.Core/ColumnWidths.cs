using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public enum TileDetail { Compact, Normal, Full }

public static class ColumnWidths
{
    public const double Default = 290;
    public const double Min = 180;
    public const double Max = 720;

    public const double CompactBelow = 200;
    public const double FullFrom = 380;

    public static double Clamp(double width) => double.IsNaN(width) ? Default : Math.Round(Math.Clamp(width, Min, Max));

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

public static class TileText
{
    static readonly Regex Image = new(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    static readonly Regex Link = new(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    static readonly Regex Marks = new(@"\*\*|__|`", RegexOptions.Compiled);
    static readonly Regex LineStart = new(@"^\s*(#{1,6}\s+|[-*+]\s+(\[[ xX]\]\s+)?|\d+[.)]\s+|>\s?)", RegexOptions.Compiled);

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

    public static string InColumn(DateTime? since, DateTime now)
    {
        if (since is not { } s) return "";
        var days = (int)Math.Floor((now.Date - s.Date).TotalDays);
        return days <= 0 ? "in this column since today" : days == 1 ? "in this column 1 day" : $"in this column {days} days";
    }
}
