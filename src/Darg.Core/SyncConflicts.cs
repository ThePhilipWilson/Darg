using System.Globalization;
using Darg.Core.Sync.Adapters;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Darg.Core.Sync;

public enum ConflictKind
{
    Edited,
    MineDeleted,
    TheirsDeleted,
}

public enum SyncKeep { Theirs, Mine, Done }

public sealed record SyncSide(byte[]? Content, MachineMark? Machine)
{
    public static SyncSide Text(string? text, MachineMark? machine) =>
        new(text is null ? null : new UTF8Encoding(false).GetBytes(text), machine);
}

public sealed record SyncSides(string Path, SyncSide Mine, SyncSide Theirs, byte[]? Base = null);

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

    public static SyncConflict? From(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["path"] is not { Length: > 0 } path) return null;
        if (!DateTimeOffset.TryParse((string?)o["when"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) return null;
        if (SyncConflicts.KindFrom((string?)o["kind"]) is not { } kind) return null;
        var files = o["mineFiles"] is JsonArray a ? a.Select(f => (string?)f).OfType<string>().ToList() : [];
        return new SyncConflict(path, when, kind, MachineFrom(o["theirs"]), MachineFrom(o["mine"]), files);
    }
}

public static class SyncConflicts
{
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

    public static string Normal(string path)
    {
        var p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        if (p.Length == 0 || Path.IsPathRooted(p) || p.StartsWith('/') || p.Split('/').Any(s => s is ".." or ""))
            throw new ArgumentException($"Not a path inside the synced folder: {path}", nameof(path));
        return p;
    }

    public static string MineName(string path, int n = 1) => MineCopy.For(path.Replace('\\', '/'), n);

    public static List<SyncConflict> List(string root, IFileStore? store = null) => Parse(ReadText(Files(store), FileIn(root)));

    static IFileStore Files(IFileStore? store) => store ?? SyncLockSeams.Files;

    public static List<SyncConflict> KeepAll(string root, IEnumerable<SyncSides> files, DateTimeOffset? when = null, IFileStore? store = null, TimeProvider? clock = null)
    {
        var all = files.ToList();
        var record = all.Where(IsRecord).ToList();
        var kept = new List<SyncConflict>();
        foreach (var f in record.Concat(all.Except(record)))
            if (Keep(root, f, when, store, clock) is { } c) kept.Add(c);
        return kept;
    }

    static bool IsRecord(SyncSides s) => string.Equals(Normal(s.Path), FileName, StringComparison.OrdinalIgnoreCase);

    public static SyncConflict? Keep(string root, SyncSides sides, DateTimeOffset? when = null, IFileStore? store = null, TimeProvider? clock = null)
    {
        var files = Files(store);
        var path = Normal(sides.Path);
        var file = Full(root, path);
        var (mine, theirs) = (sides.Mine.Content, sides.Theirs.Content);

        if (IsRecord(sides))
        {
            var merged = Merge(Text(sides.Base), Text(mine), Text(theirs));
            WriteAtomic(files, file, Utf8.GetBytes(merged));
            return null;
        }
        if (mine is null && theirs is null)
        {
            if (files.Exists(file)) files.Delete(file);
            return null;
        }
        if (mine is not null && theirs is not null && mine.AsSpan().SequenceEqual(theirs))
        {
            Write(files, file, mine);
            return null;
        }

        var rows = List(root, files);
        var earlier = rows.FirstOrDefault(r => Same(r.Path, path));
        var mineFiles = (earlier?.MineFiles ?? []).Where(f => files.Exists(Full(root, f))).ToList();
        ConflictKind kind;
        if (mine is null) { kind = ConflictKind.MineDeleted; Write(files, file, theirs!); }
        else if (theirs is null) { kind = ConflictKind.TheirsDeleted; Write(files, file, mine); }
        else
        {
            kind = ConflictKind.Edited;
            Write(files, file, theirs);
            var same = mineFiles.FirstOrDefault(f => files.ReadAllBytes(Full(root, f)).AsSpan().SequenceEqual(mine));
            if (same is not null) { mineFiles.Remove(same); mineFiles.Add(same); }
            else
            {
                var n = 1;
                while (files.Exists(Full(root, MineName(path, n)))) n++;
                var name = MineName(path, n);
                Write(files, Full(root, name), mine);
                mineFiles.Add(name);
            }
        }

        var row = new SyncConflict(path, when ?? (clock ?? TimeProvider.System).GetLocalNow(), kind, sides.Theirs.Machine, sides.Mine.Machine, mineFiles);
        rows.RemoveAll(r => Same(r.Path, path));
        rows.Add(row);
        Save(files, root, rows);
        return row;
    }

    public static bool Settle(string root, string path, SyncKeep keep, IFileStore? store = null)
    {
        var files = Files(store);
        path = Normal(path);
        var rows = List(root, files);
        if (rows.FirstOrDefault(r => Same(r.Path, path)) is not { } row) return false;
        var file = Full(root, path);

        switch (row.Kind, keep)
        {
            case (ConflictKind.Edited, SyncKeep.Mine):
                var newest = row.MineFiles.Count > 0 ? Full(root, row.MineFiles[^1]) : null;
                if (newest is null || !files.Exists(newest))
                    throw new InvalidOperationException($"The .mine copy of {path} is gone, so there's no other version to keep.");
                Write(files, file, files.ReadAllBytes(newest));
                break;
            case (ConflictKind.MineDeleted, SyncKeep.Mine):
            case (ConflictKind.TheirsDeleted, SyncKeep.Theirs):
                DargSync.Deleting(file);
                if (files.Exists(file)) files.Delete(file);
                break;
        }
        DargSync.Deleting(row.MineFiles.Select(f => Full(root, f)));
        foreach (var f in row.MineFiles)
            if (files.Exists(Full(root, f))) files.Delete(Full(root, f));
        rows.Remove(row);
        Save(files, root, rows);
        return true;
    }

    public static (string? Theirs, string? Mine) Versions(string root, SyncConflict c, IFileStore? store = null)
    {
        var files = Files(store);
        var file = ReadText(files, Full(root, c.Path));
        return c.Kind switch
        {
            ConflictKind.Edited => (file, c.MineFiles.Count > 0 ? ReadText(files, Full(root, c.MineFiles[^1])) : null),
            ConflictKind.MineDeleted => (file, null),
            _ => (null, file),
        };
    }

    public static string Describe(IFileStore files, string root, SyncConflict c)
    {
        var path = c.Path;
        var seg = path.Split('/');
        var name = seg[^1];
        string? Text() => ReadText(files, Full(root, path)) ?? (c.MineFiles.Count > 0 ? ReadText(files, Full(root, c.MineFiles[^1])) : null);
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

    static void Save(IFileStore files, string root, IEnumerable<SyncConflict> rows) => WriteAtomic(files, FileIn(root), Utf8.GetBytes(Render(rows)));

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    static string? Text(byte[]? bytes) => bytes is null ? null : Utf8.GetString(bytes);

    static string? ReadText(IFileStore files, string file)
    {
        try { return files.Exists(file) ? files.ReadAllText(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static void Write(IFileStore files, string file, byte[] content)
    {
        files.CreateDirectory(Path.GetDirectoryName(file)!);
        files.WriteAllBytes(file, content);
    }

    static void WriteAtomic(IFileStore files, string file, byte[] content)
    {
        files.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        files.WriteAllBytes(tmp, content);
        files.Move(tmp, file, overwrite: true);
    }
}
