using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

/// <summary>A column a merge renamed or removed: its id, the name it has now ("" when removed), and the names it had
/// on either machine or the base that a card's Status may still carry.</summary>
public sealed record ColumnChange(string Id, string Name, IReadOnlyList<string> OldNames);

/// <summary>What <see cref="BoardJsonMerge.Merge"/> made: the merged board.json's text, its columns, the columns renamed
/// and removed (so cards still naming an old name can be put right, <see cref="Stale"/>), and a sentence per thing it
/// had to decide between the two machines.</summary>
public sealed record BoardJsonMergeResult(string Json, IReadOnlyList<Column> Columns, IReadOnlyList<ColumnChange> Renamed,
    IReadOnlyList<ColumnChange> Removed, IReadOnlyList<string> Notes)
{
    /// <summary>The cards whose Status names no list on the merged board but did name a column the merge renamed (with
    /// the column's new name) or removed (with Backlog, where <see cref="BoardStore.RemoveColumn"/> sends a removed
    /// column's cards). A Status that names a list on the merged board is left alone, even if it was a renamed column's
    /// old name: that name belongs to another column now.</summary>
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

/// <summary>A three-way merge of a board's board.json (MER-0005), for when two machines both changed it between syncs
/// and git's line merge stops on it. Pure: text in, text out, no files.
/// <list type="bullet">
/// <item>Columns by id: an add on either side is kept, a removal on either side removes (even of a column the other
/// renamed), a rename on one side wins, and the same column renamed differently on both takes theirs and says so. Two
/// columns added as the same id with different names both stay, this machine's under the next free id; added under the
/// same name, they are one column. A rename or add that leaves two columns one name gives way to the other machine's.</item>
/// <item>Column order: this machine's when only it reordered the columns both kept, else the other machine's; a column
/// added on the other side goes after the column it followed there.</item>
/// <item>Folded lists (<c>minimized</c>) by id: each side's fold or unfold stands, theirs when they disagree.</item>
/// <item><c>nextId</c>: the higher, as it is a floor only (the next id comes from the card files, MER-0001).</item>
/// <item><c>order</c>: per list, from the side that changed that list (theirs when both did); a removed column's list goes.</item>
/// <item>Any other key (the prefix, the attention column…): from the side that changed it, theirs when both did.</item>
/// </list>
/// "Ours" is this machine's board.json, "theirs" the one fetched from the other machine, "base" their last common one
/// (null or blank when the file was added on both sides).</summary>
public static class BoardJsonMerge
{
    const string Columns = "columns", Minimized = "minimized", Order = "order", NextId = "nextId";

    /// <summary>Merge three board.json texts. Throws <see cref="JsonException"/> when ours or theirs isn't a JSON object
    /// (the caller then keeps both sides, as any other conflict).</summary>
    public static BoardJsonMergeResult Merge(string? @base, string ours, string theirs)
    {
        var b = Parse(@base) ?? new JsonObject();
        var o = Parse(ours) ?? throw new JsonException("This machine's board.json is empty.");
        var t = Parse(theirs) ?? throw new JsonException("The other machine's board.json is empty.");
        var notes = new List<string>();

        var bCols = Cols(b);
        var tCols = Cols(t);
        // an id both sides added: one column when they gave it the same name, else this machine's moves to a free id
        var oMap = new Dictionary<string, string>();
        var taken = bCols.Keys.Concat(Cols(o).Keys).Concat(tCols.Keys).ToHashSet();
        var oFirst = Cols(o);
        foreach (var (id, col) in oFirst)
        {
            if (bCols.ContainsKey(id)) continue;
            var name = NameOf(col);
            var theirsCol = tCols.GetValueOrDefault(id);
            if (theirsCol is not null && Same(NameOf(theirsCol), name)) continue; // the same add on both
            if (tCols.FirstOrDefault(c => !bCols.ContainsKey(c.Key) && !oFirst.ContainsKey(c.Key) && Same(NameOf(c.Value), name)) is { Key: { } same })
                oMap[id] = same; // both added a column of this name: one column, the other machine's id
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

        // which columns stay, and their names
        var all = bCols.Keys.Concat(oCols.Keys).Concat(tCols.Keys).Distinct().ToList();
        var names = new Dictionary<string, string>();
        var fromOurs = new HashSet<string>(); // named by this machine alone: gives way in a clash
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
            else if (nt is null) { names[id] = no; fromOurs.Add(id); }
            else if (Same(no, nt) || Same(no, nb)) names[id] = nt;
            else if (Same(nt, nb)) { names[id] = no; fromOurs.Add(id); }
            else
            {
                names[id] = nt;
                notes.Add($"{nb ?? id} was renamed to {no} on this machine and to {nt} on the other: kept {nt}.");
            }
        }

        // column order: this machine's only when it alone reordered the columns all three have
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

        // two columns one name: the one this machine named gives way to the other machine's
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
                dropped[loser] = winner; // an added column: it's the other machine's column of that name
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
            foreach (var (from, to) in dropped.Where(d => d.Value == id))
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

        // every key, in the other machine's order, then this one's, then the base's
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

    /// <summary>A Status or column name as <see cref="BoardStore.PlaceOf"/> compares them.</summary>
    internal static string Norm(string? s) => Regex.Replace((s ?? "").Trim(), @"\s+", " ");
    internal static bool Same(string? a, string? b) => a is not null && b is not null && Norm(a).Equals(Norm(b), StringComparison.OrdinalIgnoreCase);

    static JsonObject? Parse(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
            : JsonNode.Parse(text) as JsonObject ?? throw new JsonException("board.json isn't a JSON object.");

    /// <summary>A side's columns by id, in its order (the first of a repeated id).</summary>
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

    /// <summary>Give a side's columns new ids (its folded lists and order follow); a column mapped onto an id the side
    /// already has is taken out, as it is that column.</summary>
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

    /// <summary>The folded lists, three ways by id: each side's change stands, theirs when they disagree; only lists the
    /// merged board has. Null (no key) when none is folded.</summary>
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

    /// <summary>The cards' order, a list at a time from the side that changed that list (theirs when both did); only
    /// lists the merged board has.</summary>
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

    /// <summary>One key, three ways: the side that changed it, theirs when both did (and a note says so).</summary>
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
