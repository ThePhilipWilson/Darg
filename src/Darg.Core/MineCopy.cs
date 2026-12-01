namespace Darg.Core;

/// <summary>The copy a sync conflict leaves beside a file (auto-sync's "keeping both sides", AUT-0002): this machine's
/// version as <c>&lt;name&gt;.mine&lt;ext&gt;</c> (<c>WOR-0201 - Title.mine.md</c>, <c>wall.mine.json</c>) while the
/// file itself holds the other machine's. Every reader of <c>.darg</c> leaves these out, so one never shows as a
/// second card, note, report, artifact or flow, and a card's copy never counts towards the next id.</summary>
public static class MineCopy
{
    public const string Mark = ".mine";

    /// <summary>Whether a file (a path or a bare name) is a conflict's <c>.mine</c> copy: its name before the extension
    /// ends in <c>.mine</c>, or, for a file with no extension, the name itself does.</summary>
    public static bool Is(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0) return false;
        return Path.GetFileNameWithoutExtension(name).EndsWith(Mark, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(Mark, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The <c>.mine</c> copy's path for a file: <c>items/WOR-0201 - Title.md</c> → <c>items/WOR-0201 - Title.mine.md</c>.</summary>
    public static string For(string path)
    {
        var ext = Path.GetExtension(path);
        return path[..^ext.Length] + Mark + ext;
    }
}
