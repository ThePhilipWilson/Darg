using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record ColumnChange(string Id, string Name, IReadOnlyList<string> OldNames);

public sealed record BoardJsonMergeResult(string Json, IReadOnlyList<Column> Columns, IReadOnlyList<ColumnChange> Renamed,
    IReadOnlyList<ColumnChange> Removed, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<(Card Card, string Status)> Stale(IEnumerable<Card> cards)
    {
        var stale = new List<(Card, string)>();
        foreach (var card in cards)
        {
            if (BoardStore.PlaceOf(card.Status, Columns) != Board.Unsorted) continue;
            var name = BoardJsonMerge.Norm(card.Status);
            if (Renamed.FirstOrDefault(r => r.OldNames.Any(o => BoardJsonMerge.Same(o, name))) is { } renamed)
                stale.Add((card, renamed.Name));
            else if (Removed.Any(r => r.OldNames.Any(o => BoardJsonMerge.Same(o, name))))
                stale.Add((card, "Backlog"));
        }
        return stale;
    }
}

public static class BoardJsonMerge
{
    const string Columns = "columns", Minimized = "minimized", Order = "order", NextId = "nextId";

    public static BoardJsonMergeResult Merge(string? @base, string ours, string theirs)
    {
        var b = Parse(@base) ?? new JsonObject();
        var o = Parse(ours) ?? throw new JsonException("This machine's board.json is empty.");
        var t = Parse(theirs) ?? throw new JsonException("The other machine's board.json is empty.");
        var notes = new List<string>();

        var bCols = Cols(b);
        var tCols = Cols(t);
        var oMap = new Dictionary<string, string>();
        var taken = bCols.Keys.Concat(Cols(o).Keys).Concat(tCols.Keys).ToHashSet();
        var oFirst = Cols(o);
        foreach (var (id, col) in oFirst)
        {
            if (bCols.ContainsKey(id)) continue;
            var name = NameOf(col);
            var theirsCol = tCols.GetValueOrDefault(id);
            if (theirsCol is not null && Same(NameOf(theirsCol), name)) continue;
            if (tCols.FirstOrDefault(c => !bCols.ContainsKey(c.Key) && !oFirst.ContainsKey(c.Key) && Same(NameOf(c.Value), name)) is { Key: { } same })
                oMap[id] = same;
            else if (theirsCol is not null)
            {
                var fresh = FreeId(taken);
                taken.Add(fresh);
                oMap[id] = fresh;
                notes.Add($"Both machines added a column as {id}: the other machine's {NameOf(theirsCol)} keeps it, this one's {name} is now {fresh}.");
            }
        }
        Remap(o, oMap);
        var oCols = Cols(o);

        var all = bCols.Keys.Concat(oCols.Keys).Concat(tCols.Keys).Distinct().ToList();
        var names = new Dictionary<string, string>();
        var fromOurs = new HashSet<string>();
        var removed = new List<ColumnChange>();
        foreach (var id in all)
        {
            var nb = bCols.TryGetValue(id, out var bc) ? NameOf(bc) : null;
            var no = oCols.TryGetValue(id, out var oc) ? NameOf(oc) : null;
            var nt = tCols.TryGetValue(id, out var tc) ? NameOf(tc) : null;
            if (nb is not null && (no is null || nt is null))
            {
                removed.Add(new ColumnChange(id, "", Distinct(nb, no, nt)));
                if (no is not null && !Same(no, nb))
                    notes.Add($"{nb} was renamed to {no} on this machine and removed on the other: it's removed.");
                else if (nt is not null && !Same(nt, nb))
                    notes.Add($"{nb} was renamed to {nt} on the other machine and removed on this one: it's removed.");
                continue;
            }
            if (no is null) names[id] = nt!;
            else if (nt is not null && (Same(no, nt) || Same(no, nb))) names[id] = nt;
            else if (nt is null || Same(nt, nb)) { names[id] = no; fromOurs.Add(id); }
            else
            {
                names[id] = nt;
                notes.Add($"{nb ?? id} was renamed to {no} on this machine and to {nt} on the other: kept {nt}.");
            }
        }

        var shared = all.Where(id => bCols.ContainsKey(id) && oCols.ContainsKey(id) && tCols.ContainsKey(id)).ToHashSet();
        bool Moved(Dictionary<string, JsonObject> side) =>
            !side.Keys.Where(shared.Contains).SequenceEqual(bCols.Keys.Where(shared.Contains));
        var (first, second) = Moved(oCols) && !Moved(tCols) ? (oCols, tCols) : (tCols, oCols);
        var order = first.Keys.Where(names.ContainsKey).ToList();
        var secondIds = second.Keys.ToList();
        for (var i = 0; i < secondIds.Count; i++)
        {
            if (!names.ContainsKey(secondIds[i]) || order.Contains(secondIds[i])) continue;
            var after = -1;
            for (var j = i - 1; j >= 0 && after < 0; j--) after = order.IndexOf(secondIds[j]);
            order.Insert(after + 1, secondIds[i]);
        }

        var dropped = new Dictionary<string, string>();
        foreach (var id in order.ToList())
        {
            var clash = order.FirstOrDefault(x => x != id && !dropped.ContainsKey(x) && Same(names[x], names[id]));
            if (clash is null || dropped.ContainsKey(id)) continue;
            var loser = fromOurs.Contains(id) && !fromOurs.Contains(clash) ? id
                : fromOurs.Contains(clash) && !fromOurs.Contains(id) ? clash
                : order.IndexOf(id) > order.IndexOf(clash) ? id : clash;
            var winner = loser == id ? clash : id;
            if (!bCols.ContainsKey(loser))
            {
                dropped[loser] = winner;
                notes.Add($"Both machines have a column named {names[winner]} now: kept the other machine's.");
                continue;
            }
            var back = bCols.TryGetValue(loser, out var bl) ? NameOf(bl) : names[loser];
            for (var n = 2; order.Any(x => x != loser && !dropped.ContainsKey(x) && Same(names[x], back)); n++)
                back = $"{(bCols.TryGetValue(loser, out var bl2) ? NameOf(bl2) : names[loser])} {n}";
            notes.Add($"{names[loser]} is the other machine's column's name too: this machine's is {back} again.");
            names[loser] = back;
        }
        order.RemoveAll(dropped.ContainsKey);
        Remap(o, dropped);

        var renamed = new List<ColumnChange>();
        foreach (var id in order)
        {
            var olds = Distinct(bCols.TryGetValue(id, out var bc) ? NameOf(bc) : null, oCols.TryGetValue(id, out var oc) ? NameOf(oc) : null,
                tCols.TryGetValue(id, out var tc) ? NameOf(tc) : null).Where(n => !Same(n, names[id])).ToList();
            foreach (var (from, _) in dropped.Where(d => d.Value == id))
                if (oCols.TryGetValue(from, out var gone) && !Same(NameOf(gone), names[id])) olds.Add(NameOf(gone));
            if (olds.Count > 0) renamed.Add(new ColumnChange(id, names[id], olds));
        }

        var columns = new JsonArray();
        foreach (var id in order)
        {
            var col = (JsonObject)(tCols.TryGetValue(id, out var tc) ? tc : oCols[id]).DeepClone();
            col["name"] = names[id];
            columns.Add(col);
        }
        var keep = order.Concat([Board.Backlog, Board.Completed, Board.Unsorted]).ToHashSet();

        var keys = t.Select(p => p.Key).Concat(o.Select(p => p.Key)).Concat(b.Select(p => p.Key)).Distinct().ToList();
        if (!keys.Contains(Columns)) keys.Insert(0, Columns);
        var merged = new JsonObject();
        foreach (var key in keys)
        {
            JsonNode? value = key switch
            {
                Columns => columns,
                Minimized => MergeSet(b[key], o[key], t[key], keep),
                Order => MergeOrder(b[key], o[key], t[key], keep),
                NextId when Number(o[key]) is { } on && Number(t[key]) is { } tn => JsonValue.Create(Math.Max(on, tn)),
                _ => Pick(key, b, o, t, notes),
            };
            if (value is not null) merged[key] = value;
        }
        var json = merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        return new BoardJsonMergeResult(json, order.Select(id => new Column(id, names[id])).ToList(), renamed, removed, notes);
    }

    internal static string Norm(string? s) => Regex.Replace((s ?? "").Trim(), @"\s+", " ");
    internal static bool Same(string? a, string? b) => a is not null && b is not null && Norm(a).Equals(Norm(b), StringComparison.OrdinalIgnoreCase);

    static JsonObject? Parse(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
            : JsonNode.Parse(text) as JsonObject ?? throw new JsonException("board.json isn't a JSON object.");

    static Dictionary<string, JsonObject> Cols(JsonObject json)
    {
        var cols = new Dictionary<string, JsonObject>();
        foreach (var c in (json[Columns] as JsonArray ?? []).OfType<JsonObject>())
            if ((string?)c["id"] is { Length: > 0 } id) cols.TryAdd(id, c);
        return cols;
    }

    static string NameOf(JsonObject col) => (string?)col["name"] ?? "";

    static List<string> Distinct(params string?[] names)
    {
        var list = new List<string>();
        foreach (var n in names.OfType<string>()) if (!list.Any(x => Same(x, n))) list.Add(n);
        return list;
    }

    static string FreeId(HashSet<string> taken)
    {
        var n = 1 + taken.Select(id => Regex.Match(id, @"^c(\d+)$")).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
        return $"c{n}";
    }

    static void Remap(JsonObject json, Dictionary<string, string> map)
    {
        if (map.Count == 0) return;
        if (json[Columns] is JsonArray cols)
            foreach (var c in cols.OfType<JsonObject>().ToList())
                if ((string?)c["id"] is { } id && map.TryGetValue(id, out var to))
                {
                    if (cols.OfType<JsonObject>().Any(x => (string?)x["id"] == to)) cols.Remove(c);
                    else c["id"] = to;
                }
        if (json[Minimized] is JsonArray min)
            json[Minimized] = new JsonArray(min.Select(x => (string?)x).OfType<string>()
                .Select(x => map.GetValueOrDefault(x, x)).Distinct().Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        if (json[Order] is JsonObject order)
            foreach (var (from, to) in map)
                if (order[from] is { } list && order[to] is null) { order.Remove(from); order[to] = list; }
                else order.Remove(from);
    }

    static JsonNode? MergeSet(JsonNode? b, JsonNode? o, JsonNode? t, HashSet<string> keep)
    {
        static List<string> Ids(JsonNode? n) => (n as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        var (bs, os, ts) = (Ids(b), Ids(o), Ids(t));
        var result = new List<string>();
        foreach (var id in ts.Concat(os).Concat(bs).Distinct())
        {
            var (inB, inO, inT) = (bs.Contains(id), os.Contains(id), ts.Contains(id));
            var on = inO == inT ? inO : inO != inB ? inO : inT;
            if (on && keep.Contains(id)) result.Add(id);
        }
        return result.Count == 0 ? null : new JsonArray(result.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    }

    static JsonNode? MergeOrder(JsonNode? b, JsonNode? o, JsonNode? t, HashSet<string> keep)
    {
        if (o is not JsonObject && t is not JsonObject) return Three(b, o, t)?.DeepClone();
        var (bo, oo, to) = (b as JsonObject ?? new JsonObject(), o as JsonObject ?? new JsonObject(), t as JsonObject ?? new JsonObject());
        var result = new JsonObject();
        foreach (var list in to.Select(p => p.Key).Concat(oo.Select(p => p.Key)).Concat(bo.Select(p => p.Key)).Distinct())
            if (keep.Contains(list) && Three(bo[list], oo[list], to[list]) is { } value)
                result[list] = value.DeepClone();
        return result;
    }

    static JsonNode? Pick(string key, JsonObject b, JsonObject o, JsonObject t, List<string> notes)
    {
        var (bv, ov, tv) = (b[key], o[key], t[key]);
        if (!JsonNode.DeepEquals(ov, tv) && !JsonNode.DeepEquals(ov, bv) && !JsonNode.DeepEquals(tv, bv))
            notes.Add($"Both machines changed {key}: kept the other machine's{(tv is null ? " (none)" : $", {tv.ToJsonString()}")}.");
        return Three(bv, ov, tv)?.DeepClone();
    }

    static JsonNode? Three(JsonNode? b, JsonNode? o, JsonNode? t) =>
        JsonNode.DeepEquals(o, t) ? o : JsonNode.DeepEquals(o, b) ? t : JsonNode.DeepEquals(t, b) ? o : t;

    static long? Number(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<long>(out var l) ? l
        : n is JsonValue s && s.TryGetValue<double>(out var d) ? (long)d : null;
}
