using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

/// <summary>How a file two machines changed differed (AUT-0001), named by the sides as recorded: <c>mine</c> is the machine
/// that met the conflict, <c>theirs</c> the one it pulled from.</summary>
public enum ConflictKind
{
    /// <summary>Both changed it: theirs is in the file, mine beside it as <c>.mine</c>.</summary>
    Edited,
    /// <summary>Mine deleted it and theirs changed it: theirs is in the file, nothing beside it.</summary>
    MineDeleted,
    /// <summary>Theirs deleted it and mine changed it: mine stays in the file, nothing beside it.</summary>
    TheirsDeleted,
}

/// <summary>Which side settles a conflict: the version recorded as theirs, the one recorded as mine, or the file as it is now
/// (after a hand edit).</summary>
public enum SyncKeep { Theirs, Mine, Done }

/// <summary>One side of a conflicted file: its content (null when that side deleted it) and the machine that wrote it.</summary>
public sealed record SyncSide(byte[]? Content, MachineMark? Machine)
{
    public static SyncSide Text(string? text, MachineMark? machine) =>
        new(text is null ? null : new UTF8Encoding(false).GetBytes(text), machine);
}

/// <summary>A file both machines changed: its path relative to the synced folder (the project's <c>.darg</c>), this machine's
/// side, the other machine's, and the common ancestor's content when known (used for <c>conflicts.json</c> itself).</summary>
public sealed record SyncSides(string Path, SyncSide Mine, SyncSide Theirs, byte[]? Base = null);

/// <summary>A row of <c>conflicts.json</c>: the file, when the conflict was met, how, which machine wrote each side, and the
/// <c>.mine</c> files holding mine's versions (newest last; more than one when the file conflicted again before being settled).</summary>
public sealed record SyncConflict(string Path, DateTimeOffset When, ConflictKind Kind, MachineMark? Theirs, MachineMark? Mine,
    IReadOnlyList<string> MineFiles)
{
    public JsonObject ToJson() => new()
    {
        ["path"] = Path,
        ["when"] = When.ToString("o", CultureInfo.InvariantCulture),
        ["kind"] = SyncConflicts.KindName(Kind),
        ["theirs"] = MachineJson(Theirs),
        ["mine"] = MachineJson(Mine),
        ["mineFiles"] = new JsonArray(MineFiles.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
    };

    static JsonObject? MachineJson(MachineMark? m) => m is null ? null : new() { ["id"] = m.Id, ["name"] = m.Name, ["os"] = m.Os };

    static MachineMark? MachineFrom(JsonNode? n) =>
        n is JsonObject o && (string?)o["id"] is { } id ? new MachineMark(id, (string?)o["name"] ?? "", (string?)o["os"] ?? "") : null;

    /// <summary>A row as written; null for one that doesn't read.</summary>
    public static SyncConflict? From(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["path"] is not { Length: > 0 } path) return null;
        if (!DateTimeOffset.TryParse((string?)o["when"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) return null;
        if (SyncConflicts.KindFrom((string?)o["kind"]) is not { } kind) return null;
        var files = o["mineFiles"] is JsonArray a ? a.Select(f => (string?)f).OfType<string>().ToList() : [];
        return new SyncConflict(path, when, kind, MachineFrom(o["theirs"]), MachineFrom(o["mine"]), files);
    }
}

/// <summary>Keeping both sides of a file two machines changed (AUT-0001), so a sync never loses anything: the other machine's
/// version goes in the file and this machine's beside it as <c>&lt;name&gt;.mine&lt;ext&gt;</c>; a delete against an edit keeps
/// the edit; each conflict is a row of <c>sync/conflicts.json</c> in the synced folder, committed with everything else so
/// either machine can settle it. No git here: a pull, or the first sync's migration, hands over the two sides.</summary>
public static class SyncConflicts
{
    /// <summary>The record, relative to the synced folder.</summary>
    public const string FileName = "sync/conflicts.json";

    public static string FileIn(string root) => Path.Combine(root, "sync", "conflicts.json");

    static readonly UTF8Encoding Utf8 = new(false);
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static string KindName(ConflictKind k) => k switch
    {
        ConflictKind.MineDeleted => "mine-deleted",
        ConflictKind.TheirsDeleted => "theirs-deleted",
        _ => "edited",
    };

    internal static ConflictKind? KindFrom(string? s) => s switch
    {
        "edited" => ConflictKind.Edited,
        "mine-deleted" => ConflictKind.MineDeleted,
        "theirs-deleted" => ConflictKind.TheirsDeleted,
        _ => null,
    };

    /// <summary>A path as rows keep it: relative, forward slashes. Refuses a rooted path or one climbing out with <c>..</c>.</summary>
    public static string Normal(string path)
    {
        var p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        if (p.Length == 0 || Path.IsPathRooted(p) || p.StartsWith('/') || p.Split('/').Any(s => s is ".." or ""))
            throw new ArgumentException($"Not a path inside the synced folder: {path}", nameof(path));
        return p;
    }

    /// <summary>The <c>.mine</c> name beside a file, as a row keeps it (forward slashes): <c>WOR-0201 - Title.md</c> to
    /// <c>WOR-0201 - Title.mine.md</c>, numbered (<c>.mine.2.md</c>) when <paramref name="n"/> is over 1. The naming is
    /// <see cref="MineCopy.For"/>'s, so every reader of <c>.darg</c> skips it (<see cref="MineCopy.Is"/>).</summary>
    public static string MineName(string path, int n = 1) => MineCopy.For(path.Replace('\\', '/'), n);

    /// <summary>The conflicts recorded in the folder, by path; none when there is no record or it doesn't read.</summary>
    public static List<SyncConflict> List(string root) => Parse(ReadText(FileIn(root)));

    /// <summary>Keep both sides of each conflicted file, <c>conflicts.json</c> itself first (merged by path, so the rows the
    /// others add land on the merged record); answers the conflicts recorded.</summary>
    public static List<SyncConflict> KeepAll(string root, IEnumerable<SyncSides> files, DateTimeOffset? when = null)
    {
        var all = files.ToList();
        var record = all.Where(IsRecord).ToList();
        var kept = new List<SyncConflict>();
        foreach (var f in record.Concat(all.Except(record)))
            if (Keep(root, f, when) is { } c) kept.Add(c);
        return kept;
    }

    static bool IsRecord(SyncSides s) => string.Equals(Normal(s.Path), FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Keep both sides of one file. Theirs goes in the file and mine beside it as <c>.mine</c> (a <c>.mine</c> already
    /// there with other content is kept, and this one numbered after it); a delete against an edit keeps the edit; the
    /// conflict is recorded. Answers the row, or null when there was nothing to keep: the same content both sides, both
    /// deleted, or <c>conflicts.json</c> itself, which is merged by path instead (<see cref="Merge"/>).</summary>
    public static SyncConflict? Keep(string root, SyncSides sides, DateTimeOffset? when = null)
    {
        var path = Normal(sides.Path);
        var file = Full(root, path);
        var (mine, theirs) = (sides.Mine.Content, sides.Theirs.Content);

        if (IsRecord(sides))
        {
            var merged = Merge(Text(sides.Base), Text(mine), Text(theirs));
            WriteAtomic(file, Utf8.GetBytes(merged));
            return null;
        }
        if (mine is null && theirs is null)
        {
            if (File.Exists(file)) File.Delete(file);
            return null;
        }
        if (mine is not null && theirs is not null && mine.AsSpan().SequenceEqual(theirs))
        {
            Write(file, mine);
            return null;
        }

        var rows = List(root);
        var earlier = rows.FirstOrDefault(r => Same(r.Path, path));
        var mineFiles = (earlier?.MineFiles ?? []).Where(f => File.Exists(Full(root, f))).ToList();
        ConflictKind kind;
        if (mine is null) { kind = ConflictKind.MineDeleted; Write(file, theirs!); }
        else if (theirs is null) { kind = ConflictKind.TheirsDeleted; Write(file, mine); }
        else
        {
            kind = ConflictKind.Edited;
            Write(file, theirs);
            var same = mineFiles.FirstOrDefault(f => File.ReadAllBytes(Full(root, f)).AsSpan().SequenceEqual(mine));
            if (same is not null) { mineFiles.Remove(same); mineFiles.Add(same); } // this version is beside it already
            else
            {
                var n = 1;
                while (File.Exists(Full(root, MineName(path, n)))) n++;
                var name = MineName(path, n);
                Write(Full(root, name), mine);
                mineFiles.Add(name);
            }
        }

        var row = new SyncConflict(path, when ?? DateTimeOffset.Now, kind, sides.Theirs.Machine, sides.Mine.Machine, mineFiles);
        rows.RemoveAll(r => Same(r.Path, path));
        rows.Add(row);
        Save(root, rows);
        return row;
    }

    /// <summary>Settle a conflict: keep theirs, keep mine, or done (the file as it is now, after a hand edit). Each deletes the
    /// <c>.mine</c> files and takes the row out of the record. False when the path has no conflict recorded. Keeping mine with
    /// its <c>.mine</c> file gone (settled by hand elsewhere) is refused, the conflict left as it was.</summary>
    public static bool Settle(string root, string path, SyncKeep keep)
    {
        path = Normal(path);
        var rows = List(root);
        if (rows.FirstOrDefault(r => Same(r.Path, path)) is not { } row) return false;
        var file = Full(root, path);

        switch (row.Kind, keep)
        {
            case (ConflictKind.Edited, SyncKeep.Mine):
                var newest = row.MineFiles.Count > 0 ? Full(root, row.MineFiles[^1]) : null;
                if (newest is null || !File.Exists(newest))
                    throw new InvalidOperationException($"The .mine copy of {path} is gone, so there's no other version to keep.");
                Write(file, File.ReadAllBytes(newest));
                break;
            case (ConflictKind.MineDeleted, SyncKeep.Mine):
            case (ConflictKind.TheirsDeleted, SyncKeep.Theirs):
                DargSync.Deleting(file);
                if (File.Exists(file)) File.Delete(file);
                break;
        }
        DargSync.Deleting(row.MineFiles.Select(f => Full(root, f)));
        foreach (var f in row.MineFiles)
            if (File.Exists(Full(root, f))) File.Delete(Full(root, f));
        rows.Remove(row);
        Save(root, rows);
        return true;
    }

    /// <summary>Both versions of a conflicted file as they are now (AUT-0007, for the Sync panel): theirs and mine, each
    /// null where that side deleted it. Edited: theirs is the file, mine its newest <c>.mine</c> copy; a delete against an
    /// edit: the file is the side that edited. A file or copy gone since (settled by hand) reads as null.</summary>
    public static (string? Theirs, string? Mine) Versions(string root, SyncConflict c)
    {
        var file = ReadText(Full(root, c.Path));
        return c.Kind switch
        {
            ConflictKind.Edited => (file, c.MineFiles.Count > 0 ? ReadText(Full(root, c.MineFiles[^1])) : null),
            ConflictKind.MineDeleted => (file, null),
            _ => (null, file),
        };
    }

    /// <summary>What a conflicted file is, in words, for listing it as the thing it is rather than a path (AUT-0007): "card
    /// SYN-0001 round the coins" (from its heading, else its file name), "note Groceries" (its first line), "report on
    /// AUT-0002 …" (its title), "board Main's columns", "the notes wall's columns", "saved agent …", "conflict record", else
    /// the path. Read from the file, or its <c>.mine</c> copy when the file is gone.</summary>
    public static string Describe(IFileStore files, string root, SyncConflict c)
    {
        var path = c.Path;
        var seg = path.Split('/');
        var name = seg[^1];
        string? Text() => ReadText(Full(root, path)) ?? (c.MineFiles.Count > 0 ? ReadText(Full(root, c.MineFiles[^1])) : null);
        switch (seg[0].ToLowerInvariant())
        {
            case "tasks" when seg.Length >= 4 && seg[2] == "items" && name.EndsWith(".md", StringComparison.OrdinalIgnoreCase):
                if (Text() is { } t && BoardStore.Parse(t, name) is { } card) return $"card {card.Id} {card.Title}";
                var stem = Path.GetFileNameWithoutExtension(name);
                var dash = stem.IndexOf(" - ", StringComparison.Ordinal);
                return dash > 0 ? $"card {stem[..dash]} {stem[(dash + 3)..]}" : $"card {stem}";
            case "tasks" when seg.Length == 3 && name.Equals("board.json", StringComparison.OrdinalIgnoreCase):
                return $"board {seg[1]}'s columns";
            case "notes" when name.Equals("wall.json", StringComparison.OrdinalIgnoreCase):
                return "the notes wall's columns";
            case "notes" when name.EndsWith(".md", StringComparison.OrdinalIgnoreCase):
                var first = Text() is { } nt && NoteStore.Parse(nt, Path.GetFileNameWithoutExtension(name)) is { } note
                    ? note.Text.Split('\n').Select(l => l.Trim().TrimStart('#').Trim()).FirstOrDefault(l => l.Length > 0) : null;
                return $"note {Cut(first ?? Path.GetFileNameWithoutExtension(name))}";
            case "reports" when name.EndsWith(".md", StringComparison.OrdinalIgnoreCase):
                if (Text() is { } rt && ReportStore.Parse(rt, name, files) is { } r)
                    return r.Card.Length > 0 && !r.Title.StartsWith(r.Card, StringComparison.OrdinalIgnoreCase) ? $"report on {r.Card} {r.Title}" : $"report {r.Title}";
                return $"report {Path.GetFileNameWithoutExtension(name)}";
            case "agents" or "chats" when seg.Length >= 2:
                return $"saved {(seg[0] == "agents" ? "agent" : "chat")} {seg[1]}";
            case "sync":
                return "conflict record";
            default:
                return path;
        }
    }

    static string Cut(string s) => s.Length <= 60 ? s : s[..57].TrimEnd() + "…";

    /// <summary>Two machines' <c>conflicts.json</c> merged by path: a row both have the same, or changed on one side only, is
    /// that row; one changed on both is the one met later, with both rows' <c>.mine</c> files; a row on one side only is kept, unless the common ancestor had it
    /// unchanged, which means the other side settled it. With no ancestor every row is kept. Rows sorted by path.</summary>
    public static string Merge(string? baseJson, string? mine, string? theirs)
    {
        var b = ByPath(baseJson);
        var m = ByPath(mine);
        var t = ByPath(theirs);
        var rows = new List<SyncConflict>();
        foreach (var path in m.Keys.Concat(t.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            m.TryGetValue(path, out var mr);
            t.TryGetValue(path, out var tr);
            b.TryGetValue(path, out var br);
            var row = (mr, tr) switch
            {
                ({ }, { }) when Equal(mr, tr) => mr,
                ({ }, { }) when Equal(mr, br) => tr,
                ({ }, { }) when Equal(tr, br) => mr,
                ({ }, { }) => Later(mr, tr),
                ({ }, null) => Equal(mr, br) ? null : mr,
                (null, { }) => Equal(tr, br) ? null : tr,
                _ => null,
            };
            if (row is not null) rows.Add(row);
        }
        return Render(rows);
    }

    /// <summary>The row met later, carrying the other's <c>.mine</c> files too (first), so settling deletes every copy.</summary>
    static SyncConflict Later(SyncConflict mine, SyncConflict theirs)
    {
        var (early, late) = theirs.When > mine.When ? (mine, theirs) : (theirs, mine);
        var files = early.MineFiles.Where(f => !late.MineFiles.Contains(f, StringComparer.OrdinalIgnoreCase)).Concat(late.MineFiles).ToList();
        return late with { MineFiles = files };
    }

    static Dictionary<string, SyncConflict> ByPath(string? json)
    {
        var d = new Dictionary<string, SyncConflict>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Parse(json)) d[r.Path] = r;
        return d;
    }

    static bool Equal(SyncConflict? a, SyncConflict? b) =>
        a is not null && b is not null && a.ToJson().ToJsonString() == b.ToJson().ToJsonString();

    static List<SyncConflict> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonNode.Parse(json)?["conflicts"] is JsonArray a ? a.Select(SyncConflict.From).OfType<SyncConflict>().ToList() : [];
        }
        catch (JsonException) { return []; }
    }

    static string Render(IEnumerable<SyncConflict> rows) =>
        new JsonObject
        {
            ["conflicts"] = new JsonArray(rows.OrderBy(r => r.Path, StringComparer.Ordinal).Select(r => (JsonNode)r.ToJson()).ToArray()),
        }.ToJsonString(Indented).Replace("\r\n", "\n") + "\n";

    static void Save(string root, IEnumerable<SyncConflict> rows) => WriteAtomic(FileIn(root), Utf8.GetBytes(Render(rows)));

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    static string? Text(byte[]? bytes) => bytes is null ? null : Utf8.GetString(bytes);

    static string? ReadText(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static void Write(string file, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
    }

    static void WriteAtomic(string file, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllBytes(tmp, content);
        File.Move(tmp, file, overwrite: true);
    }
}
