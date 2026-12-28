using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record Card(string Id, string Title, string Status, string Priority, string Type,
    IReadOnlyList<string> Labels, string File, string Description, DateTime? Created = null, DateTime? Moved = null)
{
    public DateTime? InColumnSince => Moved ?? Created;
    public string Sections { get; init; } = "";
    public TicketScore Quality => TicketQuality.Score(this);
    public IReadOnlyList<string> BlockedBy { get; init; } = [];
    public string? Blocked { get; init; }
    public string? BlockedUntil { get; init; }
    public string? Rank { get; init; }
    public bool HasBlockers => BlockedBy.Count > 0 || Blocked is not null;
    public int Number => int.TryParse(Id[(Id.LastIndexOf('-') + 1)..], out var n) ? n : int.MaxValue;
    public string Kind => Type.Trim() is { Length: > 0 } t ? t : CardTypes.Task;
    public bool IsBug => Kind.Equals(CardTypes.Bug, StringComparison.OrdinalIgnoreCase);
    public bool IsStory => Kind.Equals(CardTypes.Story, StringComparison.OrdinalIgnoreCase);

    public bool SameAs(Card other) => this with { Labels = other.Labels, BlockedBy = other.BlockedBy } == other
        && Labels.SequenceEqual(other.Labels) && BlockedBy.SequenceEqual(other.BlockedBy);
}

public static class ListSync
{
    public static void Sync<T>(IList<T> shown, IReadOnlyList<T> want) where T : class
    {
        var keep = new HashSet<T>(want, ReferenceEqualityComparer.Instance);
        for (var i = shown.Count - 1; i >= 0; i--)
            if (!keep.Contains(shown[i])) shown.RemoveAt(i);
        for (var i = 0; i < want.Count; i++)
        {
            if (i < shown.Count && ReferenceEquals(shown[i], want[i])) continue;
            var at = -1;
            for (var j = i + 1; j < shown.Count; j++) if (ReferenceEquals(shown[j], want[i])) { at = j; break; }
            if (at < 0) shown.Insert(i, want[i]);
            else if (shown is System.Collections.ObjectModel.ObservableCollection<T> moving) moving.Move(at, i);
            else { var item = shown[at]; shown.RemoveAt(at); shown.Insert(i, item); }
        }
    }
}

public static class CardTypes
{
    public const string Task = "Task", Bug = "Bug", Story = "Story";
    public static readonly IReadOnlyList<string> All = [Task, Bug, Story];

    public static string Guess(string text, IEnumerable<string>? labels = null) =>
        BugWords.IsMatch(text)
        || (labels ?? []).Any(l => Regex.IsMatch(l.Trim(), @"^(type\s*[:/]\s*)?bugs?$", RegexOptions.IgnoreCase))
            ? Bug : Task;

    static readonly Regex BugWords = new(
        @"^\W*bugs?\b|^\W*fix\s" +
        @"|\b(?:got|had|have|has|found|there'?s|there\s+is|spotted)\s+(?:a|an|another|some)?\s*bugs?\b" +
        @"|\b(?:a|the|this|that)\s+bugs?\s+(?:where|with|in|when|on|that|which)\b" +
        @"|\b(?:crash(?:es|ed|ing)?|broken|broke|wrong|regress(?:ion|ed)|glitch(?:es|ing|y)?|freez(?:es|ing)|hangs|hanging)\b" +
        @"|\b(?:cut\s+off|clipped|misaligned)\b" +
        @"|\b(?:doesn'?t|does\s+not|don'?t|do\s+not|isn'?t|is\s+not|aren'?t|not|stopped|no\s+longer)\s+work(?:s|ing)?\b",
        RegexOptions.IgnoreCase);
}

public sealed record Column(string Id, string Name);

public sealed class Board
{
    public const string Backlog = "backlog", Completed = "completed", Unsorted = "unsorted";

    public required string Name { get; init; }
    public required string Folder { get; init; }
    public string Prefix { get; init; } = "";
    public IReadOnlyList<Column> Columns { get; init; } = [];
    public IReadOnlyDictionary<string, List<Card>> Lists { get; init; } = new Dictionary<string, List<Card>>();
    public IReadOnlySet<string> Minimized { get; init; } = new HashSet<string>();
    public IReadOnlyList<(string Id, IReadOnlyList<string> Files)> Duplicates { get; init; } = [];

    public string? DuplicatesText => Duplicates.Count == 0 ? null
        : string.Join(" ", Duplicates.Select(d => $"{d.Id} is in {d.Files.Count} files on {Name}: {string.Join(", ", d.Files.Select(f => $"\"{f}\""))}."))
          + " Delete the stale copy in its items folder; meanwhile both show.";

    public IEnumerable<(string Id, string Name)> ListOrder()
    {
        yield return (Backlog, "Backlog");
        foreach (var c in Columns) yield return (c.Id, c.Name);
        yield return (Completed, "Completed");
        if (Lists.TryGetValue(Unsorted, out var u) && u.Count > 0) yield return (Unsorted, "Unsorted");
    }

    public IEnumerable<Card> AllCards => Lists.Values.SelectMany(l => l);
}

public static class BoardStore
{
    static readonly Regex Head = new(@"^# ([A-Z][A-Z0-9]*-\d+): (.*)$", RegexOptions.Multiline);
    static readonly Regex Field = new(@"^- \*\*(\w+):\*\*[ \t]*(.*)$", RegexOptions.Multiline);

    public static IReadOnlyList<string> List(IFileStore files, string? boardsFolder)
    {
        return boardsFolder is null || !files.DirectoryExists(boardsFolder) ? []
            : files.Folders(boardsFolder).Where(d => files.Exists(Path.Combine(d, "board.json")))
                .Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static Board Load(IFileStore files, string folder)
    {
        FileReads.Note("board", folder);
        var json = JsonNode.Parse(files.ReadAllText(Path.Combine(folder, "board.json")))!.AsObject();
        var columns = (json["columns"] as JsonArray ?? [])
            .Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).Where(c => c.Id != "").ToList();
        var cards = ReadCards(files, folder);
        if (MigrateOrder(files, folder, json, columns, cards)) cards = ReadCards(files, folder);
        var lists = new Dictionary<string, List<Card>> { [Board.Backlog] = [], [Board.Completed] = [], [Board.Unsorted] = [] };
        foreach (var c in columns) lists[c.Id] = [];
        foreach (var card in cards) lists[PlaceOf(card.Status, columns)].Add(card);

        var order = json["order"] as JsonObject;
        foreach (var (id, list) in lists)
        {
            var sorted = Ordered(list, (order?[id] as JsonArray)?.Select(x => (string?)x).OfType<string>().ToList() ?? []);
            list.Clear();
            list.AddRange(sorted);
        }
        return new Board
        {
            Name = Path.GetFileName(folder), Folder = folder, Prefix = (string?)json["prefix"] ?? "",
            Columns = columns, Lists = lists,
            Minimized = (json["minimized"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToHashSet(),
            Duplicates = cards.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => (g.Key, (IReadOnlyList<string>)g.Select(c => c.File).Order(StringComparer.OrdinalIgnoreCase).ToList()))
                .OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    static bool MigrateOrder(IFileStore files, string folder, JsonObject json, IReadOnlyList<Column> columns, IReadOnlyList<Card> cards)
    {
        if (json["order"] is not JsonObject order || !cards.Any(c => c.Rank is null)) return false;
        var wrote = false;
        foreach (var list in cards.GroupBy(c => PlaceOf(c.Status, columns)))
        {
            var unranked = list.Where(c => c.Rank is null).ToList();
            if (unranked.Count == 0) continue;
            var named = new Dictionary<string, int>();
            if (order[list.Key] is JsonArray names)
                for (var i = 0; i < names.Count; i++)
                    if ((string?)names[i] is { } id) named.TryAdd(id, i);
            var legacy = unranked.OrderBy(c => named.TryGetValue(c.Id, out var at) ? at : int.MaxValue).ThenBy(c => c.Number).ToList();
            var top = list.Where(c => c.Rank is not null).Select(c => c.Rank!).Order(StringComparer.Ordinal).LastOrDefault();
            var keys = top is null ? CardRank.Spread(legacy.Count) : KeysAfter(top, legacy.Count);
            for (var i = 0; i < legacy.Count; i++)
            {
                var key = keys[i];
                RewriteFields(folder, legacy[i], files, t => WithProperty(t, RankField, key, "Moved"));
            }
            wrote = true;
        }
        if (InSyncedDarg(files, folder))
        {
            json.Remove("order");
            WriteJson(folder, json, files);
        }
        return wrote;
    }

    static List<string> KeysAfter(string last, int count)
    {
        var keys = new List<string>(count);
        for (var i = 0; i < count; i++) keys.Add(last = CardRank.After(last));
        return keys;
    }

    static List<Card> Ordered(IEnumerable<Card> cards, IReadOnlyList<string> legacy)
    {
        var all = cards.ToList();
        var index = new Dictionary<string, int>();
        for (var i = 0; i < legacy.Count; i++) index.TryAdd(legacy[i], i);
        int At(Card c) => index.TryGetValue(c.Id, out var i) ? i : -1;
        var fresh = all.Where(c => c.Rank is null && At(c) < 0)
            .OrderBy(c => c.InColumnSince is null).ThenByDescending(c => c.InColumnSince).ThenBy(c => c.Number);
        var ranked = all.Where(c => c.Rank is not null).OrderBy(c => c.Rank, StringComparer.Ordinal).ThenBy(c => c.Number);
        var old = all.Where(c => c.Rank is null && At(c) >= 0).OrderBy(At).ThenBy(c => c.Number);
        return [.. fresh, .. ranked, .. old];
    }

    static List<(Card Card, string Rank)> Place(IReadOnlyList<Card> wanted, IReadOnlySet<string> placing)
    {
        var keep = new string?[wanted.Count];
        string? last = null;
        for (var i = 0; i < wanted.Count; i++)
            if (!placing.Contains(wanted[i].Id) && wanted[i].Rank is { } r && (last is null || string.CompareOrdinal(r, last) > 0))
                keep[i] = last = r;
        var changes = new List<(Card, string)>();
        for (var i = 0; i < wanted.Count; i++)
        {
            if (keep[i] is not null) continue;
            var end = i;
            while (end + 1 < wanted.Count && keep[end + 1] is null) end++;
            var lo = i > 0 ? keep[i - 1] : null;
            var hi = end + 1 < wanted.Count ? keep[end + 1] : null;
            var keys = lo is null && hi is null ? CardRank.Spread(end - i + 1).ToList() : [];
            for (var j = i; j <= end; j++)
            {
                var key = keys.Count > 0 ? keys[j - i] : lo = CardRank.Between(lo, hi);
                if (wanted[j].Rank != key) changes.Add((wanted[j], key));
            }
            i = end;
        }
        return changes;
    }

    static List<string> PlaceInList(string folder, IFileStore files, IReadOnlyList<Card> list, IReadOnlyList<Card> cards, int at, Func<string, string>? change = null)
    {
        var ids = cards.Select(c => c.Id).ToHashSet();
        var wanted = list.Where(c => !ids.Contains(c.Id)).ToList();
        wanted.InsertRange(Math.Clamp(at, 0, wanted.Count), cards);
        var ranks = Place(wanted, ids).ToDictionary(x => x.Card.Id, x => x.Rank);
        foreach (var c in wanted)
        {
            var moving = ids.Contains(c.Id);
            var rank = ranks.GetValueOrDefault(c.Id);
            if (!moving && rank is null) continue;
            RewriteFields(folder, c, files, t =>
            {
                if (moving && change is not null) t = change(t);
                return rank is null ? t : WithProperty(t, RankField, rank, "Moved");
            });
        }
        return wanted.Select(c => c.Id).ToList();
    }

    public const string RankField = "Rank";
    static readonly Regex RankLine = new(@"^- \*\*Rank:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    static void MirrorOrder(string folder, IFileStore files, JsonObject json, IEnumerable<string> leaving, IReadOnlyDictionary<string, List<string>> lists)
    {
        if (InSyncedDarg(files, folder)) return;
        var before = json["order"]?.ToJsonString();
        var order = json["order"] as JsonObject ?? new JsonObject();
        json["order"] = order;
        var gone = leaving.ToHashSet();
        foreach (var (_, ids) in order)
            if (ids is JsonArray a)
                foreach (var n in a.Where(x => (string?)x is { } id && gone.Contains(id)).ToList()) a.Remove(n);
        foreach (var (list, ids) in lists)
            order[list] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        if (json["order"]?.ToJsonString() != before) WriteJson(folder, json, files);
    }

    static JsonObject ReadJson(string folder, IFileStore files) => JsonNode.Parse(files.ReadAllText(Path.Combine(folder, "board.json")))!.AsObject();
    static void WriteJson(string folder, JsonObject json, IFileStore files, TimeProvider? time = null)
    {
        var path = Path.Combine(folder, "board.json");
        var text = json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        time ??= TimeProvider.System;
        var started = time.GetTimestamp();
        while (true)
        {
            try { files.WriteAllText(path, text); return; }
            catch (IOException e) when (Busy(e) && time.GetElapsedTime(started) < TimeSpan.FromSeconds(1)) { Thread.Sleep(20); }
        }
    }
    static JsonArray ColumnsOf(JsonObject json) => json["columns"] as JsonArray ?? (JsonArray)(json["columns"] = new JsonArray());

    static string ColumnName(JsonObject json, string name, string keepId = "")
    {
        name = Regex.Replace(name, @"\s+", " ").Trim();
        if (name.Length > 40) name = name[..40].TrimEnd();
        if (name.Length == 0) throw new ArgumentException("A column needs a name.");
        if (name.ToLowerInvariant() is "backlog" or "completed" or "not on a column")
            throw new ArgumentException($"{name} can't be a column's name: it's a list of its own.");
        if (ColumnsOf(json).Any(c => ((string?)c?["name"] ?? "").Equals(name, StringComparison.OrdinalIgnoreCase) && (string?)c?["id"] != keepId))
            throw new ArgumentException($"There's a {name} column already.");
        return name;
    }

    public static string AddColumn(IFileStore files, string folder, string name, int? index = null)
    {
        var json = ReadJson(folder, files);
        name = ColumnName(json, name);
        var cols = ColumnsOf(json);
        var n = 1 + cols.Select(c => (string?)c?["id"] ?? "").Select(id => Regex.Match(id, @"^c(\d+)$"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
        var id = $"c{n}";
        cols.Insert(Math.Clamp(index ?? cols.Count, 0, cols.Count), new JsonObject { ["id"] = id, ["name"] = name });
        WriteJson(folder, json, files);
        return id;
    }

    public static void RenameColumn(IFileStore files, string folder, string columnId, string name)
    {
        var json = ReadJson(folder, files);
        var col = ColumnsOf(json).OfType<JsonObject>().FirstOrDefault(c => (string?)c["id"] == columnId)
                  ?? throw new ArgumentException("There's no such column.", nameof(columnId));
        name = ColumnName(json, name, columnId);
        var cards = Load(files, folder).Lists.GetValueOrDefault(columnId) ?? [];
        col["name"] = name;
        WriteJson(folder, json, files);
        foreach (var card in cards) RewriteFields(folder, card, files, t => SetField(t, "Status", name));
    }

    public static int RemoveColumn(IFileStore files, string folder, string columnId, TimeProvider? time = null)
    {
        var json = ReadJson(folder, files);
        var cols = ColumnsOf(json);
        var col = cols.OfType<JsonObject>().FirstOrDefault(c => (string?)c["id"] == columnId)
                  ?? throw new ArgumentException("There's no such column.", nameof(columnId));
        if (cols.Count == 1) throw new ArgumentException("A board needs at least one column.");
        var board = Load(files, folder);
        var cards = board.Lists.GetValueOrDefault(columnId) ?? [];
        var backlog = board.Lists[Board.Backlog];
        cols.Remove(col);
        if (!InSyncedDarg(files, folder) && json["order"] is JsonObject order) order.Remove(columnId);
        if (json["minimized"] is JsonArray min) foreach (var x in min.Where(x => (string?)x == columnId).ToList()) min.Remove(x);
        WriteJson(folder, json, files, time);
        var now = Now(time);
        var ids = PlaceInList(folder, files, backlog, cards, backlog.Count, t => StampMoved(SetField(t, "Status", "Backlog"), now));
        MirrorOrder(folder, files, json, cards.Select(c => c.Id), new Dictionary<string, List<string>> { [Board.Backlog] = ids });
        return cards.Count;
    }

    public static void SetMinimized(IFileStore files, string folder, string listId, bool minimized)
    {
        var json = ReadJson(folder, files);
        var ids = (json["minimized"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().Where(x => x != listId).ToList();
        if (minimized) ids.Add(listId);
        if (ids.Count == 0) json.Remove("minimized");
        else json["minimized"] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        WriteJson(folder, json, files);
    }

    public static IReadOnlyList<Card> FixStatuses(IFileStore files, string folder, BoardJsonMergeResult merge, Func<DateTime>? clock = null, TimeProvider? time = null)
    {
        var done = new List<Card>();
        var now = (clock ?? (() => Now(time)))();
        foreach (var (card, status) in merge.Stale(ReadCards(files, folder)))
        {
            RewriteFields(folder, card, files, t => status == "Backlog" ? StampMoved(SetField(t, "Status", status), now) : SetField(t, "Status", status));
            done.Add(card with { Status = status });
        }
        return done;
    }

    static void RewriteFields(string folder, Card card, IFileStore files, Func<string, string> change)
    {
        var file = Path.Combine(folder, "items", card.File);
        HeldFile.Retry(() =>
        {
            var raw = files.ReadAllText(file);
            var crlf = raw.Contains("\r\n");
            var text = change(raw.Replace("\r\n", "\n"));
            files.WriteAllText(file, crlf ? text.Replace("\n", "\r\n") : text);
        }, HeldFile.ClickWait);
    }

    public static string PlaceOf(string status, IReadOnlyList<Column> columns)
    {
        var s = Regex.Replace(status.Trim(), @"\s+", " ");
        if (s.Length == 0 || s.Equals("backlog", StringComparison.OrdinalIgnoreCase)) return Board.Backlog;
        if (s.Equals("completed", StringComparison.OrdinalIgnoreCase)) return Board.Completed;
        return columns.FirstOrDefault(c => c.Name.Equals(s, StringComparison.OrdinalIgnoreCase))?.Id ?? Board.Unsorted;
    }

    public static List<Card> ReadCards(IFileStore files, string folder)
    {
        var items = Path.Combine(folder, "items");
        if (!files.DirectoryExists(items)) return [];
        using var _ = TimingLedger.Shared.Time("board read");
        return CardFileCache.Read(files, items, file => Parse(files.ReadAllText(file), Path.GetFileName(file)));
    }
    public static Card? Parse(string text, string file)
    {
        text = text.Replace("\r\n", "\n");
        var head = Head.Match(text);
        if (!head.Success) return null;
        var top = text.IndexOf("\n## ", StringComparison.Ordinal) is var h and >= 0 ? text[..h] : text;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Field.Matches(text)) fields.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
        var labels = fields.GetValueOrDefault("Labels", "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var desc = "";
        var sections = "";
        var d = text.IndexOf("\n## Description\n", StringComparison.Ordinal);
        if (d >= 0)
        {
            var rest = text[(d + "\n## Description\n".Length)..];
            var next = rest.IndexOf("\n## ", StringComparison.Ordinal);
            desc = (next >= 0 ? rest[..next] : rest).Trim();
            if (next >= 0) sections = rest[(next + 1)..].Trim();
        }
        return new Card(head.Groups[1].Value, head.Groups[2].Value.Trim(), fields.GetValueOrDefault("Status", ""),
            fields.GetValueOrDefault("Priority", ""), fields.GetValueOrDefault("Type", ""), labels, file, desc,
            StampOf(fields.GetValueOrDefault("Created", "")), StampOf(fields.GetValueOrDefault("Moved", "")))
        {
            Sections = sections, BlockedBy = Blockers.ParseIds(BlockedByLine.Match(top) is { Success: true } b ? b.Groups[1].Value : ""),
            Blocked = BlockedLine.Match(top) is { Success: true } w && CardWait.OneLine(w.Groups[1].Value) is { Length: > 0 } why ? why : null,
            BlockedUntil = BlockedUntilLine.Match(top) is { Success: true } u && CardWait.OneLine(u.Groups[1].Value) is { Length: > 0 } until ? until : null,
            Rank = RankLine.Match(top) is { Success: true } rk ? CardRank.Parse(rk.Groups[1].Value.Trim()) : null,
        };
    }

    static readonly Regex BlockedLine = new(@"^- \*\*Blocked:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    static readonly Regex BlockedUntilLine = new(@"^- \*\*Blocked until:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    public static Card SetBlocked(IFileStore files, string folder, string cardId, string reason, string? until = null, bool move = true)
    {
        var why = CardWait.OneLine(reason);
        if (why.Length == 0) throw new ArgumentException("Say why it's blocked.", nameof(reason));
        var card = ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var when = CardWait.OneLine(until);
        RewriteFields(folder, card, files, text => WithProperty(WithProperty(text, CardWait.Field, why, "Blocked by"), CardWait.UntilField, when, CardWait.Field));
        if (move && PlaceOf(card.Status, ReadColumns(folder, files)) != Board.Backlog) Move(files, folder, cardId, Board.Backlog);
        return ReadCards(files, folder).First(c => c.Id == cardId);
    }

    public static Card ClearBlocked(IFileStore files, string folder, string cardId)
    {
        var card = ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        RewriteFields(folder, card, files, text => WithProperty(WithProperty(text, CardWait.UntilField, "", null), CardWait.Field, "", null));
        return ReadCards(files, folder).First(c => c.Id == cardId);
    }

    static List<Column> ReadColumns(string folder, IFileStore files) =>
        (ReadJson(folder, files)["columns"] as JsonArray ?? []).Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).ToList();

    static string WithProperty(string text, string name, string value, string? after)
    {
        var desc = text.IndexOf("\n## ", StringComparison.Ordinal);
        var head = desc < 0 ? text : text[..desc];
        var tail = desc < 0 ? "" : text[desc..];
        var line = new Regex($@"^- \*\*{Regex.Escape(name)}:\*\*[^\n]*(\n|$)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (line.IsMatch(head))
            return (value.Length > 0 ? line.Replace(head, m => $"- **{name}:** {value}" + m.Groups[1].Value, 1) : line.Replace(head, "", 1)) + tail;
        if (value.Length == 0) return text;
        Match? at = null;
        foreach (var n in new[] { after, "Labels", "Type", "Priority", "Status" }.OfType<string>())
            if ((at = Regex.Match(head, $@"^- \*\*{Regex.Escape(n)}:\*\*[^\n]*$", RegexOptions.Multiline)).Success) break;
        if (at is not { Success: true }) at = Field.Matches(head).LastOrDefault();
        if (at is null) return text;
        return head.Insert(at.Index + at.Length, $"\n- **{name}:** {value}") + tail;
    }

    static readonly Regex BlockedByLine = new(@"^- \*\*Blocked by:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    public static Card SetBlockedBy(IFileStore files, string folder, string cardId, IEnumerable<string> ids)
    {
        var card = ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var value = Blockers.Format(ids);
        if (Blockers.ParseIds(value).Any(id => id.Equals(cardId, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"{cardId} can't wait on itself.", nameof(ids));
        RewriteFields(folder, card, files, text => WithBlockedBy(text, value));
        return ReadCards(files, folder).First(c => c.Id == cardId);
    }

    static string WithBlockedBy(string text, string value)
    {
        var desc = text.IndexOf("\n## ", StringComparison.Ordinal);
        var head = desc < 0 ? text : text[..desc];
        var tail = desc < 0 ? "" : text[desc..];
        var line = new Regex(@"^- \*\*Blocked by:\*\*[^\n]*(\n|$)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (line.IsMatch(head))
            return (value.Length > 0 ? line.Replace(head, m => $"- **{Blockers.Field}:** {value}" + m.Groups[1].Value, 1) : line.Replace(head, "", 1)) + tail;
        if (value.Length == 0) return text;
        Match? after = null;
        foreach (var name in new[] { "Labels", "Type", "Priority", "Status" })
            if ((after = Regex.Match(head, $@"^- \*\*{name}:\*\*[^\n]*$", RegexOptions.Multiline)).Success) break;
        if (after is not { Success: true }) after = Field.Matches(head).LastOrDefault();
        if (after is null) return text;
        return head.Insert(after.Index + after.Length, $"\n- **{Blockers.Field}:** {value}") + tail;
    }

    static DateTime? StampOf(string text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    public const string MovedFormat = "yyyy-MM-dd HH:mm:ss";

    static string StampMoved(string text, DateTime when)
    {
        var value = when.ToString(MovedFormat, System.Globalization.CultureInfo.InvariantCulture);
        var line = new Regex(@"^- \*\*Moved:\*\*[^\n]*$", RegexOptions.Multiline);
        if (line.IsMatch(text)) return line.Replace(text, $"- **Moved:** {value}", 1);
        var desc = text.IndexOf("\n## ", StringComparison.Ordinal);
        var head = desc < 0 ? text : text[..desc];
        Match? after = null;
        foreach (var name in new[] { "Done", "Created" })
            if ((after = Regex.Match(head, $@"^- \*\*{name}:\*\*[^\n]*$", RegexOptions.Multiline)).Success) break;
        if (after is not { Success: true }) after = Field.Matches(head).LastOrDefault();
        if (after is null) return text;
        return text.Insert(after.Index + after.Length, $"\n- **Moved:** {value}");
    }

    public static void MarkMoved(IFileStore files, string folder, Card card, DateTime? when = null, TimeProvider? time = null) =>
        RewriteFields(folder, card, files, t => StampMoved(t, when ?? Now(time)));

    static DateTime Now(TimeProvider? time) => (time ?? TimeProvider.System).GetLocalNow().DateTime;

    public static string MoveToDone(IFileStore files, string folder, string cardId, TimeProvider? time = null)
    {
        var done = Load(files, folder).Columns.LastOrDefault()?.Id ?? Board.Completed;
        Move(files, folder, cardId, done, time: time);
        if (done != Board.Completed && ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId) is { } card)
            RewriteFields(folder, card, files, t => SetField(t, "Done", Now(time).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        return done;
    }

    public static string MoveToDoneWhenFree(IFileStore files, string folder, string cardId, TimeSpan within, TimeSpan? every = null) =>
        HeldFile.Retry(() => MoveToDone(files, folder, cardId), within, every);

    public static void SetRank(IFileStore files, string folder, string cardId, string rank)
    {
        if (!CardRank.IsValid(rank)) throw new ArgumentException($"\"{rank}\" isn't a rank.", nameof(rank));
        var card = ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        RewriteFields(folder, card, files, t => WithProperty(t, RankField, rank, "Moved"));
    }

    internal static bool Busy(IOException e) => HeldFile.Busy(e);

    public static void Move(IFileStore files, string folder, string cardId, string toList, string? beforeId = null, TimeProvider? time = null)
    {
        var json = ReadJson(folder, files);
        var columns = (json["columns"] as JsonArray ?? [])
            .Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).Where(c => c.Id != "").ToList();
        string status = toList switch
        {
            Board.Backlog => "Backlog",
            Board.Completed => "Completed",
            _ => columns.FirstOrDefault(c => c.Id == toList)?.Name
                 ?? throw new ArgumentException($"No list {toList} on this board.", nameof(toList)),
        };
        var board = Load(files, folder);
        var card = board.AllCards.FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var others = board.Lists[toList].Where(c => c.Id != cardId).ToList();
        var at = beforeId is null ? -1 : others.FindIndex(c => c.Id == beforeId);
        var now = Now(time);
        var ids = PlaceInList(folder, files, others, [card], at < 0 ? others.Count : at, text =>
        {
            text = SetField(text, "Status", status);
            if (PlaceOf(card.Status, columns) != toList) text = StampMoved(text, now);
            if (toList == Board.Completed) text = SetField(text, "Done", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            else if (card.Status.Equals("completed", StringComparison.OrdinalIgnoreCase)) text = SetField(text, "Done", "");
            return text;
        });
        MirrorOrder(folder, files, json, [cardId], new Dictionary<string, List<string>> { [toList] = ids });
    }

    public static void OrderByNumber(IFileStore files, string folder, string listId)
    {
        var json = ReadJson(folder, files);
        var board = Load(files, folder);
        if (!board.Lists.TryGetValue(listId, out var list)) throw new ArgumentException($"No list {listId} on this board.", nameof(listId));
        var sorted = list.OrderBy(c => c.Number).ThenBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var ids = PlaceInList(folder, files, sorted, [], 0);
        MirrorOrder(folder, files, json, [], new Dictionary<string, List<string>> { [listId] = ids });
    }

    public static Card Create(IFileStore files, string folder, string title, string description = "", IEnumerable<string>? labels = null,
        string priority = "", string type = "Task", TimeProvider? time = null)
    {
        title = Regex.Replace(title.Replace('\n', ' ').Replace('\r', ' '), @"\s+", " ").Trim();
        if (title.Length == 0) throw new ArgumentException("A card needs a title.", nameof(title));
        var boardPath = Path.Combine(folder, "board.json");
        var json = JsonNode.Parse(files.ReadAllText(boardPath))!.AsObject();
        var prefix = (string?)json["prefix"] is { Length: > 0 } p ? p : "T";
        var next = NextId(files, BoardsFolderOf(folder), prefix);
        var id = $"{prefix}-{next:0000}";
        var labelText = string.Join(", ", (labels ?? []).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        var text = $"# {id}: {title}\n\n- **Status:** Backlog\n- **Priority:**{(priority.Length > 0 ? " " + priority : "")}\n" +
                   $"- **Type:** {type}\n- **Labels:**{(labelText.Length > 0 ? " " + labelText : "")}\n" +
                   $"- **Created:** {Now(time):yyyy-MM-dd}\n- **Done:**\n\n## Description\n\n{description.Trim()}\n";
        var items = Path.Combine(folder, "items");
        var file = $"{id} - {FileTitle(title)}.md";
        files.WriteAllText(Path.Combine(items, file), text);

        if (!InSyncedDarg(files, folder))
        {
            json["nextId"] = next + 1;
            WriteJson(folder, json, files);
        }
        var backlog = Load(files, folder).Lists[Board.Backlog];
        var made = backlog.First(c => c.Id == id && c.File == file);
        var ids = PlaceInList(folder, files, backlog, [made], backlog.Count);
        MirrorOrder(folder, files, json, [id], new Dictionary<string, List<string>> { [Board.Backlog] = ids });
        return Parse(files.ReadAllText(Path.Combine(items, file)), file)!;
    }

    public static int NextId(IFileStore files, string boardsFolder, string prefix)
    {
        var high = 0;
        if (!files.DirectoryExists(boardsFolder)) return 1;
        var numbered = new Regex("^" + Regex.Escape(prefix) + @"-(\d+)(?!\d)");
        foreach (var b in files.Folders(boardsFolder))
        {
            var boardJson = Path.Combine(b, "board.json");
            if (!files.Exists(boardJson)) continue;
            try
            {
                if (JsonNode.Parse(files.ReadAllText(boardJson)) is JsonObject json
                    && string.Equals((string?)json["prefix"] is { Length: > 0 } p ? p : "T", prefix, StringComparison.Ordinal))
                    high = Math.Max(high, ((int?)json["nextId"] ?? 1) - 1);
            }
            catch (Exception swallowed) when (swallowed is System.IO.IOException or System.UnauthorizedAccessException or System.Text.Json.JsonException or System.FormatException or System.InvalidOperationException) { }
            foreach (var sub in new[] { "items", ".deleted" })
            {
                var dir = Path.Combine(b, sub);
                if (!files.DirectoryExists(dir)) continue;
                foreach (var file in files.Files(dir, "*.md"))
                {
                    if (MineCopy.Is(file)) continue;
                    if (numbered.Match(Path.GetFileName(file)) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n))
                        high = Math.Max(high, n);
                    string text;
                    try { text = files.ReadAllText(file); }
                    catch (IOException) { continue; }
                    if (Head.Match(text.Replace("\r\n", "\n")) is { Success: true } h && numbered.Match(h.Groups[1].Value) is { Success: true } hm
                        && int.TryParse(hm.Groups[1].Value, out var hn)) high = Math.Max(high, hn);
                }
            }
        }
        return high == int.MaxValue ? high : high + 1;
    }

    static string BoardsFolderOf(string folder) =>
        Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\', '/')) ?? folder;

    public static bool InSyncedDarg(IFileStore files, string folder)
    {
        for (var d = Path.GetFullPath(folder).TrimEnd('\\', '/'); d is not null; d = Path.GetDirectoryName(d))
            if (Path.GetFileName(d).Equals(".darg", StringComparison.OrdinalIgnoreCase)) return ProjectData.IsSynced(files, d);
        return false;
    }

    public const string AttentionName = "For Human Attention";

    public static readonly IReadOnlyList<string> DefaultColumns = ["To Do", "In Progress", AttentionName, "Done"];

    public static bool EnsureAttentionColumn(IFileStore files, string folder)
    {
        var json = ReadJson(folder, files);
        var cols = ColumnsOf(json);
        var legacy = cols.OfType<JsonObject>().FirstOrDefault(c => Regex.Replace(((string?)c["name"] ?? "").Trim(), @"\s+", " ").Equals("Needs Phil Attention", StringComparison.OrdinalIgnoreCase));
        var changed = false;
        if (legacy is not null && !cols.Any(c => ((string?)c?["name"] ?? "").Equals(AttentionName, StringComparison.OrdinalIgnoreCase)))
        {
            RenameColumn(files, folder, (string)legacy["id"]!, AttentionName);
            changed = true;
            json = ReadJson(folder, files);
        }
        if (json["attentionColumn"] is not null) return changed;
        var columns = Load(files, folder).Columns;
        if (columns.Count > 0 && AttentionColumn.Find(columns) is not null && InSyncedDarg(files, folder)) return changed;
        if (columns.Count > 0 && AttentionColumn.Find(columns) is null)
        {
            AddColumn(files, folder, AttentionName, columns.Count >= 2 ? columns.Count - 1 : null);
            json = ReadJson(folder, files);
        }
        json["attentionColumn"] = true;
        WriteJson(folder, json, files);
        return true;
    }

    public static string CreateBoard(IFileStore files, string boardsFolder, string name, IEnumerable<string>? columns = null, string? prefix = null)
    {
        name = Regex.Replace(name.Replace('\n', ' ').Replace('\r', ' '), @"\s+", " ").Trim();
        if (name.Length == 0) throw new ArgumentException("A board needs a name.", nameof(name));
        if (FileTitle(name) != name || name.StartsWith('.'))
            throw new ArgumentException("A board's name is its folder's name: no / \\ : * ? \" < > |, and not starting with a dot.", nameof(name));
        files.CreateDirectory(boardsFolder);
        var folder = Path.Combine(boardsFolder, name);
        if (files.DirectoryExists(folder)) throw new ArgumentException($"There is already a board or folder called {name}.", nameof(name));
        var cols = (columns ?? DefaultColumns).Select(c => Regex.Replace(c, @"\s+", " ").Trim()).Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cols.Any(c => c.Equals("Backlog", StringComparison.OrdinalIgnoreCase) || c.Equals("Completed", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Backlog and Completed are always there; they can't be columns too.", nameof(columns));
        prefix = prefix?.Trim().ToUpperInvariant() is { Length: > 0 } given ? given
            : List(files, boardsFolder).Select(b => { try { return (string?)JsonNode.Parse(files.ReadAllText(Path.Combine(boardsFolder, b, "board.json")))?["prefix"]; } catch (Exception) { return null; } })
                .FirstOrDefault(p => p is { Length: > 0 }) ?? "T";
        if (!Regex.IsMatch(prefix, "^[A-Z][A-Z0-9]*$")) throw new ArgumentException("A prefix is letters and digits, starting with a letter.", nameof(prefix));
        files.CreateDirectory(Path.Combine(folder, "items"));
        var json = new JsonObject
        {
            ["columns"] = new JsonArray(cols.Select((c, i) => (JsonNode)new JsonObject { ["id"] = $"c{i + 1}", ["name"] = c }).ToArray()),
            ["prefix"] = prefix,
            ["version"] = 1,
            ["nextId"] = NextId(files, boardsFolder, prefix),
            ["order"] = new JsonObject { [Board.Backlog] = new JsonArray() },
        };
        if (InSyncedDarg(files, boardsFolder)) { json.Remove("nextId"); json.Remove("order"); }
        files.WriteAllText(Path.Combine(folder, "board.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        return folder;
    }

    public static Card Transfer(IFileStore files, string fromFolder, string toFolder, string cardId, TimeProvider? time = null)
    {
        if (string.Equals(Path.GetFullPath(fromFolder).TrimEnd('\\', '/'), Path.GetFullPath(toFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("That is the board it's on.", nameof(toFolder));
        var card = ReadCards(files, fromFolder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        if (ReadCards(files, toFolder).Any(c => c.Id == cardId))
            throw new ArgumentException($"The other board already has a card {cardId}.", nameof(cardId));
        var toPath = Path.Combine(toFolder, "board.json");
        var to = JsonNode.Parse(files.ReadAllText(toPath))!.AsObject();
        var columns = (to["columns"] as JsonArray ?? [])
            .Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).Where(c => c.Id != "").ToList();
        var place = PlaceOf(card.Status, columns);
        if (place == Board.Unsorted) place = Board.Backlog;

        var items = Path.Combine(toFolder, "items");
        files.CreateDirectory(items);
        var target = Path.Combine(items, card.File);
        if (files.Exists(target)) throw new ArgumentException($"The other board already has a file {card.File}.", nameof(cardId));
        DargSync.Deleting(Path.Combine(fromFolder, "items", card.File));
        files.Move(Path.Combine(fromFolder, "items", card.File), target, overwrite: false);
        if (place == Board.Backlog && !card.Status.Equals("backlog", StringComparison.OrdinalIgnoreCase))
        {
            var raw = files.ReadAllText(target);
            var crlf = raw.Contains("\r\n");
            var text = StampMoved(SetField(raw.Replace("\r\n", "\n"), "Status", "Backlog"), Now(time));
            files.WriteAllText(target, crlf ? text.Replace("\n", "\r\n") : text);
        }

        MirrorOrder(fromFolder, files, ReadJson(fromFolder, files), [cardId], new Dictionary<string, List<string>>());

        var landed = Load(files, toFolder).Lists[place];
        var moved = landed.First(c => c.Id == cardId && c.File == card.File);
        var ids = PlaceInList(toFolder, files, landed, [moved], landed.Count);
        var prefix = (string?)to["prefix"] is { Length: > 0 } p ? p : "T";
        if (!InSyncedDarg(files, toFolder))
        {
            to["nextId"] = Math.Max((int?)to["nextId"] ?? 1, NextId(files, BoardsFolderOf(toFolder), prefix));
            WriteJson(toFolder, to, files);
        }
        MirrorOrder(toFolder, files, to, [cardId], new Dictionary<string, List<string>> { [place] = ids });
        return ReadCards(files, toFolder).First(c => c.Id == cardId);
    }

    public static void Delete(IFileStore files, string folder, string cardId)
    {
        var card = ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var bin = Path.Combine(folder, ".deleted");
        files.CreateDirectory(bin);
        DargSync.Deleting(Path.Combine(folder, "items", card.File));
        files.Move(Path.Combine(folder, "items", card.File), Path.Combine(bin, card.File), overwrite: true);
    }

    public static Card Update(IFileStore files, string folder, string cardId, string? title = null, string? description = null,
        IEnumerable<string>? labels = null, string? priority = null, string? type = null)
    {
        var card = ReadCards(files, folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var path = Path.Combine(folder, "items", card.File);
        var raw = files.ReadAllText(path);
        var crlf = raw.Contains("\r\n");
        var text = raw.Replace("\r\n", "\n");
        if (title is not null)
        {
            title = Regex.Replace(title.Replace('\n', ' '), @"\s+", " ").Trim();
            if (title.Length == 0) throw new ArgumentException("A card needs a title.", nameof(title));
            text = new Regex($@"^# {Regex.Escape(cardId)}: .*$", RegexOptions.Multiline).Replace(text, $"# {cardId}: {title}", 1);
        }
        if (labels is not null)
            text = SetField(text, "Labels", string.Join(", ", labels.Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)));
        if (priority is not null) text = SetField(text, "Priority", priority.Trim());
        if (type is not null)
        {
            var t = type.Trim() is { Length: > 0 } given ? given : CardTypes.Task;
            if (Regex.IsMatch(text, @"^- \*\*Type:\*\*", RegexOptions.Multiline)) text = SetField(text, "Type", t);
            else
            {
                var after = new Regex(@"^- \*\*(Priority|Status):\*\*[^\n]*$", RegexOptions.Multiline).Matches(text).LastOrDefault();
                if (after is not null) text = text.Insert(after.Index + after.Length, $"\n- **Type:** {t}");
            }
        }
        if (description is not null)
        {
            const string head = "\n## Description\n";
            var d = text.IndexOf(head, StringComparison.Ordinal);
            if (d < 0) text = text.TrimEnd('\n') + "\n" + head + "\n" + description.Trim() + "\n";
            else
            {
                var start = d + head.Length;
                var next = text.IndexOf("\n## ", start, StringComparison.Ordinal);
                var tail = next >= 0 ? text[next..] : "\n";
                text = text[..start] + "\n" + description.Trim() + "\n" + tail;
            }
        }
        files.WriteAllText(path, crlf ? text.Replace("\n", "\r\n") : text);
        var file = card.File;
        if (title is not null && title != card.Title)
        {
            var wanted = $"{cardId} - {FileTitle(title)}.md";
            var to = Path.Combine(folder, "items", wanted);
            if (wanted != card.File && !files.Exists(to)) { DargSync.Deleting(path); files.Move(path, to, overwrite: false); file = wanted; }
        }
        return Parse(text, file)!;
    }

    public static string FileTitle(string title)
    {
        var s = title.Replace('/', ' ').Replace('\\', ' ');
        s = Regex.Replace(s, @"[<>:""|?*\x00-\x1f]", "");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length > 60) s = s[..60];
        s = s.TrimEnd(' ', '.');
        return MineCopy.OutOfTheWay(s);
    }

    static string SetField(string text, string name, string value)
    {
        var line = new Regex($@"^- \*\*{Regex.Escape(name)}:\*\*[^\n]*$", RegexOptions.Multiline);
        var repl = value.Length > 0 ? $"- **{name}:** {value}" : $"- **{name}:**";
        return line.IsMatch(text) ? line.Replace(text, repl, 1) : text;
    }
}
