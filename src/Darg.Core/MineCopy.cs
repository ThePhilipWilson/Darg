using System.Globalization;
using System.Text.RegularExpressions;

namespace Darg.Core.Sync;

/// <summary>The copy a sync conflict leaves beside a file (auto-sync's "keeping both sides", AUT-0001 / AUT-0002): this
/// machine's version as <c>&lt;name&gt;.mine&lt;ext&gt;</c> (<c>WOR-0201 - Title.mine.md</c>, <c>wall.mine.json</c>) while the
/// file itself holds the other machine's; <c>.mine.2</c>, <c>.mine.3</c>… when the file conflicted again before the first was
/// settled. Every reader of <c>.darg</c> leaves these out, so one never shows as a second card, note, report, artifact or
/// flow, and a card's copy never counts towards the next id.</summary>
public static class MineCopy
{
    public const string Mark = ".mine";

    /// <summary>The mark at the end of a name: <c>.mine</c>, or <c>.mine.&lt;n&gt;</c> for a numbered copy.</summary>
    static readonly Regex Tail = new(@"\.mine(\.\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether a file (a path or a bare name) is a conflict's <c>.mine</c> copy: its name before the extension
    /// ends in <c>.mine</c> or <c>.mine.&lt;n&gt;</c>, or, for a file with no extension, the name itself does.</summary>
    public static bool Is(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0) return false;
        return Tail.IsMatch(Path.GetFileNameWithoutExtension(name)) || Tail.IsMatch(name);
    }

    /// <summary>The <c>.mine</c> copy's path for a file: <c>items/WOR-0201 - Title.md</c> → <c>items/WOR-0201 - Title.mine.md</c>,
    /// numbered before the extension when <paramref name="n"/> is over 1 (<c>Title.mine.2.md</c>).</summary>
    public static string For(string path, int n = 1)
    {
        var ext = Path.GetExtension(path);
        return path[..^ext.Length] + Mark + (n > 1 ? "." + n.ToString(CultureInfo.InvariantCulture) : "") + ext;
    }

    /// <summary>A name (a card's title as it goes in its file name) moved out of the copy's shape: a trailing
    /// <c>.mine</c> or <c>.mine.2</c> becomes <c> mine</c> or <c> mine 2</c>, so the file is never taken for a copy.</summary>
    public static string OutOfTheWay(string name)
    {
        while (Tail.Match(name) is { Success: true } m)
            name = name[..m.Index].TrimEnd(' ', '.') + " mine" + (m.Groups[1].Success ? " " + m.Groups[1].Value[1..] : "");
        return name;
    }
}
