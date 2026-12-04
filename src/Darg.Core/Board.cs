using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core;

/// <summary>A card: one markdown file in the board's items folder.</summary>
public sealed record Card(string Id, string Title, string Status, string Priority, string Type,
    IReadOnlyList<string> Labels, string File, string Description, DateTime? Created = null, DateTime? Moved = null)
{
    /// <summary>When it entered its current column: its Moved line, else Created (a date only), else unknown (WOR-0146).</summary>
    public DateTime? InColumnSince => Moved ?? Created;
    /// <summary>The sections after the description (## Where, ## Done when, ## How to check…), as written; empty when
    /// it has none. The ticket quality score reads them (WOR-0156), and a change to them is a change to the card.</summary>
    public string Sections { get; init; } = "";
    /// <summary>How ready it is to pick up cold: a star out of 3 (WOR-0156). Worked out on each read, never kept: a
    /// kept one would ride along into a <c>with</c> copy and into the record's equality.</summary>
    public TicketScore Quality => TicketQuality.Score(this);
    /// <summary>The ids of the cards it waits on, from its <c>- **Blocked by:**</c> line (WOR-0172, <see cref="Blockers"/>),
    /// upper-cased, in the order written; empty when it has none.</summary>
    public IReadOnlyList<string> BlockedBy { get; init; } = [];
    /// <summary>Why it can't be worked yet when that isn't another card, from its <c>- **Blocked:**</c> line (WOR-0248,
    /// <see cref="CardWait"/>); null when it has none.</summary>
    public string? Blocked { get; init; }
    /// <summary>When that wait ends, from its <c>- **Blocked until:**</c> line, as written (<see cref="CardWait.ParseUntil"/>); null when none.</summary>
    public string? BlockedUntil { get; init; }
    /// <summary>Its place in its list, from its <c>- **Rank:**</c> line (MER-0003, a <see cref="CardRank"/> key); null when it has
    /// none or the line isn't a valid key, and the card then goes by when it arrived (<see cref="BoardStore.Load"/>).</summary>
    public string? Rank { get; init; }
    /// <summary>Anything holds it up: a Blocked by line naming cards, or a Blocked reason.</summary>
    public bool HasBlockers => BlockedBy.Count > 0 || Blocked is not null;
    public int Number => int.TryParse(Id[(Id.LastIndexOf('-') + 1)..], out var n) ? n : int.MaxValue;
    /// <summary>Its type, Task when the file leaves it blank.</summary>
    public string Kind => Type.Trim() is { Length: > 0 } t ? t : CardTypes.Task;
    public bool IsBug => Kind.Equals(CardTypes.Bug, StringComparison.OrdinalIgnoreCase);
    /// <summary>A story: done cards wrapped up into one (<see cref="Stories"/>).</summary>
    public bool IsStory => Kind.Equals(CardTypes.Story, StringComparison.OrdinalIgnoreCase);

    /// <summary>The same card as read before: every field alike, labels by their contents (a record's own == compares the lists by reference).</summary>
    public bool SameAs(Card other) => this with { Labels = other.Labels, BlockedBy = other.BlockedBy } == other
        && Labels.SequenceEqual(other.Labels) && BlockedBy.SequenceEqual(other.BlockedBy);
}

/// <summary>Bring a shown list (an ObservableCollection a view is bound to) to a wanted one by removing, moving and
/// inserting only what differs, so items that stay keep their controls (WOR-0076: rebuilding the whole board on
/// every card change froze the window for half a second each time). Items are compared by reference.</summary>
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

/// <summary>The types a card can have: Task, Bug, and Story (done cards wrapped up into one, WOR-0074). A card
/// file may name another (Tatty's own types, or one typed by hand); it's kept as written.</summary>
public static class CardTypes
{
    public const string Task = "Task", Bug = "Bug", Story = "Story";
    public static readonly IReadOnlyList<string> All = [Task, Bug, Story];

    /// <summary>The type to give a card made from words someone wrote (a note, an issue): Bug when a label is
    /// bug, bugs or type: bug, or the words say something is wrong, written any of the ways people put it
    /// (<see cref="BugWords"/>); else Task. Philip's post-its said "got a bug with", "had a bug where", "fix
    /// ...", "is broken" as often as "Bug: ..." (WOR-0082). A wrong guess costs a click in the card panel.</summary>
    public static string Guess(string text, IEnumerable<string>? labels = null) =>
        BugWords.IsMatch(text)
        || (labels ?? []).Any(l => Regex.IsMatch(l.Trim(), @"^(type\s*[:/]\s*)?bugs?$", RegexOptions.IgnoreCase))
            ? Bug : Task;

    /// <summary>Words that say a bug: opening with "bug" ("Bug: ...", "[bug] ...", "Bugs in ...") or "fix"; a bug
    /// had or found ("got a bug with", "there's a bug", "the bug where"); something broken, crashing, not
    /// working, wrong, hanging or glitching, or drawn cut off, clipped or misaligned. Mentioning bugs in passing ("ticket types, task and bug") isn't one.</summary>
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

/// <summary>A board as read from disk: its columns and the cards in each list (backlog, each column,
/// completed, and unsorted for a Status that names no list), each in its cards' Rank order (<see cref="BoardStore.Load"/>).</summary>
public sealed class Board
{
    public const string Backlog = "backlog", Completed = "completed", Unsorted = "unsorted";

    public required string Name { get; init; }
    public required string Folder { get; init; }
    public string Prefix { get; init; } = "";
    public IReadOnlyList<Column> Columns { get; init; } = [];
    public IReadOnlyDictionary<string, List<Card>> Lists { get; init; } = new Dictionary<string, List<Card>>();
    /// <summary>Lists shown folded to a narrow strip (board.json's "minimized"; Tatty keeps keys it doesn't know).</summary>
    public IReadOnlySet<string> Minimized { get; init; } = new HashSet<string>();
    /// <summary>Ids that more than one card file claims, with those files. Both cards still show; nothing
    /// that reads the board may assume an id is one card. Two files with one id come from a rename that left the old
    /// file behind (a git checkout of a renamed card where the old name is ignored, a copy made by hand).</summary>
    public IReadOnlyList<(string Id, IReadOnlyList<string> Files)> Duplicates { get; init; } = [];

    /// <summary>What to tell the person about <see cref="Duplicates"/>; null when there are none.</summary>
    public string? DuplicatesText => Duplicates.Count == 0 ? null
        : string.Join(" ", Duplicates.Select(d => $"{d.Id} is in {d.Files.Count} files on {Name}: {string.Join(", ", d.Files.Select(f => $"\"{f}\""))}."))
          + " Delete the stale copy in its items folder; meanwhile both show.";

    /// <summary>Lists in display order: backlog, the columns, completed.</summary>
    public IEnumerable<(string Id, string Name)> ListOrder()
    {
        yield return (Backlog, "Backlog");
        foreach (var c in Columns) yield return (c.Id, c.Name);
        yield return (Completed, "Completed");
        if (Lists.TryGetValue(Unsorted, out var u) && u.Count > 0) yield return (Unsorted, "Unsorted");
    }

    public IEnumerable<Card> AllCards => Lists.Values.SelectMany(l => l);
}

/// <summary>Reads and writes boards in Tatty's format, so Tatty and Obsidian see the same files:
/// &lt;folder&gt;/board.json ({columns:[{id,name}], prefix, nextId, order:{list:[ids]}}) and
/// &lt;folder&gt;/items/&lt;ID&gt; - &lt;title&gt;.md with "- **Field:** value" lines. A card's place in its list is a Rank line in
/// its own file (MER-0003), so moving a card writes only that card; board.json's order is kept as a mirror of it for the
/// third-party app, except on a board in a synced .darg (<see cref="InSyncedDarg"/>), where Darg never writes it.</summary>
public static class BoardStore
{
    static readonly Regex Head = new(@"^# ([A-Z][A-Z0-9]*-\d+): (.*)$", RegexOptions.Multiline);
    static readonly Regex Field = new(@"^- \*\*(\w+):\*\*[ \t]*(.*)$", RegexOptions.Multiline);

    /// <summary>The boards in a project's boards folder: every subfolder with a board.json.</summary>
    public static IReadOnlyList<string> List(string? boardsFolder) =>
        boardsFolder is null || !Directory.Exists(boardsFolder) ? []
            : Directory.GetDirectories(boardsFolder).Where(d => File.Exists(Path.Combine(d, "board.json")))
                .Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static Board Load(string folder)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "board.json")))!.AsObject();
        var columns = (json["columns"] as JsonArray ?? [])
            .Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).Where(c => c.Id != "").ToList();
        var cards = ReadCards(folder);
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

    /// <summary>A list's cards in the order they show (MER-0003): first the cards with no Rank that board.json's order
    /// doesn't name either (moved in by their Status line alone, by an agent or a hand edit), newest arrival first (their
    /// Moved line, else Created; the plan's third Question); then the ranked cards by Rank, ties by number; then, on a board
    /// not yet brought over to ranks, the cards with no Rank that the old order names, in that order.</summary>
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

    /// <summary>Ranks for a list in the order wanted, changing as few cards as it can (MER-0003): every card keeps its Rank
    /// while the ranks kept still rise strictly down the list, and the rest (the cards in <paramref name="placing"/>, cards
    /// with none, and the second of two that tie) get keys between the kept ones around them. Returns the cards whose Rank
    /// changes, with the new key. A list with no rank at all gets <see cref="CardRank.Spread"/>, which depends only on how
    /// many cards it has, so two machines ranking the same list write the same keys.</summary>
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

    /// <summary>Put cards into a list at <paramref name="at"/> (the end when past it) as one block in the order given, and write
    /// the Rank lines that takes (<see cref="Place"/>), each placed card's other changes (<paramref name="change"/>: Status,
    /// Moved…) in the same write. <paramref name="list"/> is the list's cards as shown now; the cards placed may be among
    /// them. Returns the list's ids in their new order, for board.json's mirror.</summary>
    static List<string> PlaceInList(string folder, IReadOnlyList<Card> list, IReadOnlyList<Card> cards, int at, Func<string, string>? change = null)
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
            RewriteFields(folder, c, t =>
            {
                if (moving && change is not null) t = change(t);
                return rank is null ? t : WithProperty(t, RankField, rank, "Moved");
            });
        }
        return wanted.Select(c => c.Id).ToList();
    }

    /// <summary>The Rank line's name (MER-0003).</summary>
    public const string RankField = "Rank";
    static readonly Regex RankLine = new(@"^- \*\*Rank:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>Keep board.json's order as a mirror of the ranks (MER-0003), on a board outside a synced .darg: the ids in
    /// <paramref name="leaving"/> taken out of every list, then each list in <paramref name="lists"/> set to the ids given.
    /// Writes nothing in a synced .darg, and nothing when the order is already so.</summary>
    static void MirrorOrder(string folder, JsonObject json, IEnumerable<string> leaving, IReadOnlyDictionary<string, List<string>> lists)
    {
        if (InSyncedDarg(folder)) return;
        var before = json["order"]?.ToJsonString();
        var order = json["order"] as JsonObject ?? new JsonObject();
        json["order"] = order;
        var gone = leaving.ToHashSet();
        foreach (var (_, ids) in order)
            if (ids is JsonArray a)
                foreach (var n in a.Where(x => (string?)x is { } id && gone.Contains(id)).ToList()) a.Remove(n);
        foreach (var (list, ids) in lists)
            order[list] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        if (json["order"]?.ToJsonString() != before) WriteJson(folder, json);
    }

    static JsonObject ReadJson(string folder) => JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "board.json")))!.AsObject();
    static void WriteJson(string folder, JsonObject json) =>
        File.WriteAllText(Path.Combine(folder, "board.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
    static JsonArray ColumnsOf(JsonObject json) => json["columns"] as JsonArray ?? (JsonArray)(json["columns"] = new JsonArray());

    /// <summary>A usable column name, as Tatty checks it: one line, at most 40 characters, not a list of
    /// its own (Backlog, Completed) and not another column's name. Throws with why not.</summary>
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

    /// <summary>Add a column (at the end, or at index among the columns), with the next free cN id as Tatty
    /// names them. Returns its id.</summary>
    public static string AddColumn(string folder, string name, int? index = null)
    {
        var json = ReadJson(folder);
        name = ColumnName(json, name);
        var cols = ColumnsOf(json);
        var n = 1 + cols.Select(c => (string?)c?["id"] ?? "").Select(id => Regex.Match(id, @"^c(\d+)$"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
        var id = $"c{n}";
        cols.Insert(Math.Clamp(index ?? cols.Count, 0, cols.Count), new JsonObject { ["id"] = id, ["name"] = name });
        WriteJson(folder, json);
        return id;
    }

    /// <summary>Rename a column: board.json, and the Status line of every card in it (a card's Status is
    /// its column's name, so they would fall out of it otherwise).</summary>
    public static void RenameColumn(string folder, string columnId, string name)
    {
        var json = ReadJson(folder);
        var col = ColumnsOf(json).OfType<JsonObject>().FirstOrDefault(c => (string?)c["id"] == columnId)
                  ?? throw new ArgumentException("There's no such column.", nameof(columnId));
        name = ColumnName(json, name, columnId);
        var cards = Load(folder).Lists.GetValueOrDefault(columnId) ?? [];
        col["name"] = name;
        WriteJson(folder, json);
        foreach (var card in cards) RewriteFields(folder, card, t => SetField(t, "Status", name));
    }

    /// <summary>Remove a column. Its cards go to the end of the backlog, as Tatty does; a board keeps at
    /// least one column. Returns how many cards moved.</summary>
    public static int RemoveColumn(string folder, string columnId)
    {
        var json = ReadJson(folder);
        var cols = ColumnsOf(json);
        var col = cols.OfType<JsonObject>().FirstOrDefault(c => (string?)c["id"] == columnId)
                  ?? throw new ArgumentException("There's no such column.", nameof(columnId));
        if (cols.Count == 1) throw new ArgumentException("A board needs at least one column.");
        var board = Load(folder);
        var cards = board.Lists.GetValueOrDefault(columnId) ?? [];
        var backlog = board.Lists[Board.Backlog];
        cols.Remove(col);
        if (!InSyncedDarg(folder) && json["order"] is JsonObject order) order.Remove(columnId);
        if (json["minimized"] is JsonArray min) foreach (var x in min.Where(x => (string?)x == columnId).ToList()) min.Remove(x);
        WriteJson(folder, json);
        // its cards go to the end of the backlog, in the order they had (MER-0003)
        var now = DateTime.Now;
        var ids = PlaceInList(folder, backlog, cards, backlog.Count, t => StampMoved(SetField(t, "Status", "Backlog"), now));
        MirrorOrder(folder, json, cards.Select(c => c.Id), new Dictionary<string, List<string>> { [Board.Backlog] = ids });
        return cards.Count;
    }

    /// <summary>Fold a list (backlog, a column, completed) to a narrow strip, or open it again. Kept in
    /// board.json, so it stays that way next time and on every machine the board syncs to.</summary>
    public static void SetMinimized(string folder, string listId, bool minimized)
    {
        var json = ReadJson(folder);
        var ids = (json["minimized"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().Where(x => x != listId).ToList();
        if (minimized) ids.Add(listId);
        if (ids.Count == 0) json.Remove("minimized");
        else json["minimized"] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        WriteJson(folder, json);
    }

    /// <summary>After a merged board.json (MER-0005, <see cref="BoardJsonMerge"/>) is written into <paramref name="folder"/>:
    /// rewrite the Status line of every card that still names a column the merge renamed (to its new name) or removed (to
    /// Backlog, with a Moved stamp, as <see cref="RemoveColumn"/> does), so none falls into Unsorted. A card made on one
    /// machine in a column the other renamed shows in that column. Returns the cards as rewritten.</summary>
    public static IReadOnlyList<Card> FixStatuses(string folder, BoardJsonMergeResult merge)
    {
        var done = new List<Card>();
        foreach (var (card, status) in merge.Stale(ReadCards(folder)))
        {
            RewriteFields(folder, card, t => status == "Backlog" ? StampMoved(SetField(t, "Status", status), DateTime.Now) : SetField(t, "Status", status));
            done.Add(card with { Status = status });
        }
        return done;
    }

    static void RewriteFields(string folder, Card card, Func<string, string> change)
    {
        var file = Path.Combine(folder, "items", card.File);
        var raw = File.ReadAllText(file);
        var crlf = raw.Contains("\r\n");
        var text = change(raw.Replace("\r\n", "\n"));
        File.WriteAllText(file, crlf ? text.Replace("\n", "\r\n") : text, new UTF8Encoding(false));
    }

    /// <summary>Which list a Status puts a card in, as Tatty decides it.</summary>
    public static string PlaceOf(string status, IReadOnlyList<Column> columns)
    {
        var s = Regex.Replace(status.Trim(), @"\s+", " ");
        if (s.Length == 0 || s.Equals("backlog", StringComparison.OrdinalIgnoreCase)) return Board.Backlog;
        if (s.Equals("completed", StringComparison.OrdinalIgnoreCase)) return Board.Completed;
        return columns.FirstOrDefault(c => c.Name.Equals(s, StringComparison.OrdinalIgnoreCase))?.Id ?? Board.Unsorted;
    }

    public static List<Card> ReadCards(string folder)
    {
        var items = Path.Combine(folder, "items");
        if (!Directory.Exists(items)) return [];
        var cards = new List<Card>();
        foreach (var file in Directory.GetFiles(items, "*.md"))
        {
            if (MineCopy.Is(file)) continue; // a sync conflict's copy, not a second card (AUT-0002)
            var card = Parse(File.ReadAllText(file), Path.GetFileName(file));
            if (card is not null) cards.Add(card);
        }
        return cards;
    }

    public static Card? Parse(string text, string file)
    {
        text = text.Replace("\r\n", "\n");
        var head = Head.Match(text);
        if (!head.Success) return null;
        // the properties: everything above the first section, so a line quoted in the description isn't taken for one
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

    /// <summary>The Blocked and Blocked until lines among the properties (WOR-0248).</summary>
    static readonly Regex BlockedLine = new(@"^- \*\*Blocked:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    static readonly Regex BlockedUntilLine = new(@"^- \*\*Blocked until:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>Mark a card blocked by something that isn't a card (WOR-0248): its Blocked line (and Blocked until, or none)
    /// written, replaced where they are, else added after Blocked by (else Labels, Type, Priority, Status); and, with
    /// <paramref name="move"/>, the card moved to the backlog. Returns the card as saved.</summary>
    public static Card SetBlocked(string folder, string cardId, string reason, string? until = null, bool move = true)
    {
        var why = CardWait.OneLine(reason);
        if (why.Length == 0) throw new ArgumentException("Say why it's blocked.", nameof(reason));
        var card = ReadCards(folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var when = CardWait.OneLine(until);
        RewriteFields(folder, card, text => WithProperty(WithProperty(text, CardWait.Field, why, "Blocked by"), CardWait.UntilField, when, CardWait.Field));
        if (move && PlaceOf(card.Status, ReadColumns(folder)) != Board.Backlog) Move(folder, cardId, Board.Backlog);
        return ReadCards(folder).First(c => c.Id == cardId);
    }

    /// <summary>Clear a card's Blocked and Blocked until lines (WOR-0248). It stays in whatever list it is in (the backlog,
    /// as a rule), ready to pick up. Returns the card as saved.</summary>
    public static Card ClearBlocked(string folder, string cardId)
    {
        var card = ReadCards(folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        RewriteFields(folder, card, text => WithProperty(WithProperty(text, CardWait.UntilField, "", null), CardWait.Field, "", null));
        return ReadCards(folder).First(c => c.Id == cardId);
    }

    static List<Column> ReadColumns(string folder) =>
        (ReadJson(folder)["columns"] as JsonArray ?? []).Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).ToList();

    /// <summary>A property line among those above the description, set to <paramref name="value"/> where it is, taken out for
    /// "", else added after the first of <paramref name="after"/>, Labels, Type, Priority, Status there (else the last property).</summary>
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

    /// <summary>The Blocked by line among the properties (above the description): <see cref="Field"/> takes one word only.</summary>
    static readonly Regex BlockedByLine = new(@"^- \*\*Blocked by:\*\*[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>Set a card's Blocked by line (WOR-0172): replaced where it is, else added after Labels (else Type, Priority,
    /// Status, else the last property); no ids takes the line out. Returns the card as saved.</summary>
    public static Card SetBlockedBy(string folder, string cardId, IEnumerable<string> ids)
    {
        var card = ReadCards(folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var value = Blockers.Format(ids);
        if (Blockers.ParseIds(value).Any(id => id.Equals(cardId, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"{cardId} can't wait on itself.", nameof(ids));
        RewriteFields(folder, card, text => WithBlockedBy(text, value));
        return ReadCards(folder).First(c => c.Id == cardId);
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

    /// <summary>The Moved line's format: a date and a time (Created is a date only).</summary>
    public const string MovedFormat = "yyyy-MM-dd HH:mm:ss";

    /// <summary>Set a card's Moved line (when it entered its column; WOR-0146), adding it after Done, else Created, else the
    /// last field when the file has none. Tatty and Obsidian ignore a field they don't know.</summary>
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

    /// <summary>Stamp a card's Moved line now, for a column change made outside <see cref="Move"/> (an agent editing the file).</summary>
    public static void MarkMoved(string folder, Card card, DateTime? when = null) =>
        RewriteFields(folder, card, t => StampMoved(t, when ?? DateTime.Now));

    /// <summary>Move a card to its board's done column (the last; Completed when the board has none) with today's Done
    /// date, as a card agent finishing is told to (WOR-0253: a flow that takes a card to done, once it passes). Says the
    /// list it went to.</summary>
    public static string MoveToDone(string folder, string cardId)
    {
        var done = Load(folder).Columns.LastOrDefault()?.Id ?? Board.Completed;
        Move(folder, cardId, done);
        if (done != Board.Completed && ReadCards(folder).FirstOrDefault(c => c.Id == cardId) is { } card)
            RewriteFields(folder, card, t => SetField(t, "Done", DateTime.Now.ToString("yyyy-MM-dd")));
        return done;
    }

    /// <summary><see cref="MoveToDone"/>, tried again every <paramref name="every"/> while a file it writes is held by another
    /// reader or writer, up to <paramref name="within"/> (WOR-0253: a flow passing sets off a read of every board, which the
    /// move then met, leaving a card that passed its QA short of done). A move is safe to repeat. Blocks: call it off the UI
    /// thread. A file still held after that, or any other failure, is thrown.</summary>
    public static string MoveToDoneWhenFree(string folder, string cardId, TimeSpan within, TimeSpan? every = null)
    {
        var until = DateTime.UtcNow + within;
        while (true)
        {
            try { return MoveToDone(folder, cardId); }
            catch (IOException e) when (Busy(e) && DateTime.UtcNow < until) { Thread.Sleep(every ?? TimeSpan.FromMilliseconds(100)); }
        }
    }

    /// <summary>An IOException that a moment's wait may clear: a file in use, not one missing.</summary>
    static bool Busy(IOException e) => e is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException or EndOfStreamException);

    /// <summary>Move a card to a list (backlog, a column id or completed), before another card or at the
    /// end: sets its Status line (and Done date, going to or from completed) and a Rank between its new neighbours
    /// (MER-0003), all in its own file. Only that card's file changes, except when it lands in a list whose cards have no
    /// ranks yet (they are ranked as they show) or beside two that tie. board.json's order follows as a mirror outside a
    /// synced .darg (<see cref="MirrorOrder"/>).</summary>
    public static void Move(string folder, string cardId, string toList, string? beforeId = null)
    {
        var json = ReadJson(folder);
        var columns = (json["columns"] as JsonArray ?? [])
            .Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).Where(c => c.Id != "").ToList();
        string status = toList switch
        {
            Board.Backlog => "Backlog",
            Board.Completed => "Completed",
            _ => columns.FirstOrDefault(c => c.Id == toList)?.Name
                 ?? throw new ArgumentException($"No list {toList} on this board.", nameof(toList)),
        };
        var board = Load(folder);
        var card = board.AllCards.FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var others = board.Lists[toList].Where(c => c.Id != cardId).ToList();
        var at = beforeId is null ? -1 : others.FindIndex(c => c.Id == beforeId);
        var now = DateTime.Now;
        var ids = PlaceInList(folder, others, [card], at < 0 ? others.Count : at, text =>
        {
            text = SetField(text, "Status", status);
            if (PlaceOf(card.Status, columns) != toList) text = StampMoved(text, now);
            if (toList == Board.Completed) text = SetField(text, "Done", now.ToString("yyyy-MM-dd"));
            else if (card.Status.Equals("completed", StringComparison.OrdinalIgnoreCase)) text = SetField(text, "Done", "");
            return text;
        });
        MirrorOrder(folder, json, [cardId], new Dictionary<string, List<string>> { [toList] = ids });
    }

    /// <summary>Add a card to the backlog: the next ID (<see cref="NextId"/>: past every card file in the project's boards
    /// folder, deleted ones too), a file named as Tatty names them, and a Rank after the backlog's last card (MER-0003).
    /// board.json's nextId and order are written as mirrors, except on a board in a synced .darg (MER-0001, MER-0003),
    /// where two machines making cards apart would make them a merge conflict every time. Returns the card.</summary>
    public static Card Create(string folder, string title, string description = "", IEnumerable<string>? labels = null,
        string priority = "", string type = "Task")
    {
        title = Regex.Replace(title.Replace('\n', ' ').Replace('\r', ' '), @"\s+", " ").Trim();
        if (title.Length == 0) throw new ArgumentException("A card needs a title.", nameof(title));
        // WOR-0274: two cards made at once (a plan's Make all beside Fettle's new-card, or two copies of Darg on one boards
        // folder) both read the same next id before either file is written, so the id is picked and its file written
        // holding a lock on the boards folder
        using var idLock = IdLock.Take(BoardsFolderOf(folder));
        var boardPath = Path.Combine(folder, "board.json");
        var json = JsonNode.Parse(File.ReadAllText(boardPath))!.AsObject();
        var prefix = (string?)json["prefix"] is { Length: > 0 } p ? p : "T";
        var next = NextId(BoardsFolderOf(folder), prefix);
        var id = $"{prefix}-{next:0000}";
        var labelText = string.Join(", ", (labels ?? []).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        var text = $"# {id}: {title}\n\n- **Status:** Backlog\n- **Priority:**{(priority.Length > 0 ? " " + priority : "")}\n" +
                   $"- **Type:** {type}\n- **Labels:**{(labelText.Length > 0 ? " " + labelText : "")}\n" +
                   $"- **Created:** {DateTime.Now:yyyy-MM-dd}\n- **Done:**\n\n## Description\n\n{description.Trim()}\n";
        var items = Path.Combine(folder, "items");
        Directory.CreateDirectory(items);
        var file = $"{id} - {FileTitle(title)}.md";
        File.WriteAllText(Path.Combine(items, file), text, new UTF8Encoding(false));

        if (!InSyncedDarg(folder)) // a mirror for the third-party board app; a synced .darg's would conflict
        {
            json["nextId"] = next + 1;
            WriteJson(folder, json);
        }
        var backlog = Load(folder).Lists[Board.Backlog];
        var made = backlog.First(c => c.Id == id && c.File == file);
        var ids = PlaceInList(folder, backlog, [made], backlog.Count);
        MirrorOrder(folder, json, [id], new Dictionary<string, List<string>> { [Board.Backlog] = ids });
        return Parse(File.ReadAllText(Path.Combine(items, file)), file)!;
    }

    /// <summary>The next card number for a prefix in a project's boards folder (MER-0001): one past the highest number with
    /// that prefix on any card file in any board's items/ or .deleted/ there, whatever the board's own prefix (a card moved
    /// to a board with another prefix keeps its id, and a deleted card's id is never handed out again, since reports and
    /// notes may still name it). A file counts by its name and its heading, the higher; a sync conflict's .mine copy
    /// doesn't count. The nextId in the board.json of each board there with that prefix is a floor only.</summary>
    public static int NextId(string boardsFolder, string prefix)
    {
        var high = 0;
        if (!Directory.Exists(boardsFolder)) return 1;
        var numbered = new Regex("^" + Regex.Escape(prefix) + @"-(\d+)(?!\d)");
        foreach (var b in Directory.GetDirectories(boardsFolder))
        {
            var boardJson = Path.Combine(b, "board.json");
            if (!File.Exists(boardJson)) continue;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(boardJson)) is JsonObject json
                    && string.Equals((string?)json["prefix"] is { Length: > 0 } p ? p : "T", prefix, StringComparison.Ordinal))
                    high = Math.Max(high, ((int?)json["nextId"] ?? 1) - 1);
            }
            catch (Exception) { } // a board.json that won't read gives no floor; its cards still count
            foreach (var sub in new[] { "items", ".deleted" })
            {
                var dir = Path.Combine(b, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.md"))
                {
                    if (MineCopy.Is(file)) continue;
                    if (numbered.Match(Path.GetFileName(file)) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n))
                        high = Math.Max(high, n);
                    string text;
                    try { text = File.ReadAllText(file); }
                    catch (IOException) { continue; } // held: its name has counted
                    if (Head.Match(text.Replace("\r\n", "\n")) is { Success: true } h && numbered.Match(h.Groups[1].Value) is { Success: true } hm
                        && int.TryParse(hm.Groups[1].Value, out var hn)) high = Math.Max(high, hn);
                }
            }
        }
        return high == int.MaxValue ? high : high + 1;
    }

    /// <summary>A lock on handing out ids in one boards folder (WOR-0274), across threads and processes on this machine: a
    /// file in the temp folder named for the boards folder, open with no sharing, deleted when let go. Kept outside the
    /// boards folder so a sync round never commits it. Waits up to <see cref="Wait"/> for another holder, then goes on
    /// without (a stuck holder mustn't stop cards being made; the board's same-id warning still catches a clash).</summary>
    internal static class IdLock
    {
        public static TimeSpan Wait = TimeSpan.FromSeconds(10);

        public static IDisposable? Take(string boardsFolder)
        {
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(Path.GetFullPath(boardsFolder).TrimEnd('\\', '/').ToUpperInvariant())))[..16];
            var dir = Path.Combine(Path.GetTempPath(), "darg-ids");
            var file = Path.Combine(dir, key + ".lock");
            var until = DateTime.UtcNow + Wait;
            while (true)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow > until) return null;
                    Thread.Sleep(15);
                }
            }
        }
    }

    /// <summary>One of two cards with one id (MER-0008) was renumbered from <paramref name="from"/> to <paramref name="to"/>
    /// on this board (WOR-0274): what on the board meant it follows. board.json's order (where it has one) names the new
    /// id where the old one stood, or right after it when another card here keeps the old id; and when none here does (the
    /// other card is on another board), each card here whose Blocked by line names the old id names the new one, since a
    /// blocker named on a card's own board is that board's card. Blocked by lines on other boards, and on this board while
    /// a card here keeps the old id, stay with the card that kept it. Returns the files it changed.</summary>
    public static List<string> FollowRenumber(string folder, string from, string to)
    {
        var changed = new List<string>();
        var cards = ReadCards(folder);
        var kept = cards.Any(c => c.Id.Equals(from, StringComparison.OrdinalIgnoreCase));
        var boardJson = Path.Combine(folder, "board.json");
        if (File.Exists(boardJson) && ReadJson(folder) is { } json && json["order"] is JsonObject order)
        {
            var before = order.ToJsonString();
            foreach (var (_, ids) in order)
            {
                if (ids is not JsonArray list) continue;
                var at = list.Select((x, i) => ((string?)x, i)).Where(p => string.Equals(p.Item1, from, StringComparison.OrdinalIgnoreCase)).Select(p => p.i).ToList();
                if (at.Count == 0 || list.Any(x => string.Equals((string?)x, to, StringComparison.OrdinalIgnoreCase))) continue;
                if (!kept) foreach (var i in at) list[i] = JsonValue.Create(to);
                else if (at.Count > 1) list[at[^1]] = JsonValue.Create(to); // both were named: the second is the newer's place
                else list.Insert(at[0] + 1, JsonValue.Create(to));
            }
            if (order.ToJsonString() != before) { WriteJson(folder, json); changed.Add(boardJson); }
        }
        if (kept) return changed;
        foreach (var card in cards)
        {
            var file = Path.Combine(folder, "items", card.File);
            var raw = File.ReadAllText(file);
            var text = raw.Replace("\r\n", "\n");
            var desc = text.IndexOf("\n## ", StringComparison.Ordinal);
            var head = desc < 0 ? text : text[..desc];
            var now = BlockedByLine.Replace(head, m => m.Value[..(m.Groups[1].Index - m.Index)] + CardRenumber.Replace(m.Groups[1].Value, from, to), 1);
            if (now == head) continue;
            var whole = now + (desc < 0 ? "" : text[desc..]);
            File.WriteAllText(file, raw.Contains("\r\n") ? whole.Replace("\n", "\r\n") : whole, new UTF8Encoding(false));
            changed.Add(file);
        }
        return changed;
    }

    /// <summary>The boards folder a board's folder is in (its parent).</summary>
    static string BoardsFolderOf(string folder) =>
        Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\', '/')) ?? folder;

    /// <summary>Whether a board (or boards) folder is inside a project's .darg that is on its own branch
    /// (<see cref="ProjectData.IsSynced"/>), where Darg writes neither board.json's nextId nor its order (MER-0001, MER-0003:
    /// the plan's first Question), so two machines making and moving cards apart never conflict on board.json.</summary>
    public static bool InSyncedDarg(string folder)
    {
        for (var d = new DirectoryInfo(Path.GetFullPath(folder).TrimEnd('\\', '/')); d is not null; d = d.Parent)
            if (d.Name.Equals(".darg", StringComparison.OrdinalIgnoreCase)) return ProjectData.IsSynced(d.FullName);
        return false;
    }

    /// <summary>The column for cards that need a person to look (WOR-0120): in every board's defaults.</summary>
    public const string AttentionName = "For Human Attention";

    public static readonly IReadOnlyList<string> DefaultColumns = ["To Do", "In Progress", AttentionName, "Done"];

    /// <summary>Bring an existing board up to the defaults (WOR-0120): a column still called Needs Phil Attention is
    /// renamed (its cards' Status lines too), and a board with no attention column gains one before its last column.
    /// Done once: board.json then carries <c>attentionColumn: true</c>, so a column removed on purpose stays removed.
    /// Returns whether it changed anything.</summary>
    public static bool EnsureAttentionColumn(string folder)
    {
        var json = ReadJson(folder);
        var cols = ColumnsOf(json);
        var legacy = cols.OfType<JsonObject>().FirstOrDefault(c => Regex.Replace(((string?)c["name"] ?? "").Trim(), @"\s+", " ").Equals("Needs Phil Attention", StringComparison.OrdinalIgnoreCase));
        var changed = false;
        if (legacy is not null && !cols.Any(c => ((string?)c?["name"] ?? "").Equals(AttentionName, StringComparison.OrdinalIgnoreCase)))
        {
            RenameColumn(folder, (string)legacy["id"]!, AttentionName);
            changed = true;
            json = ReadJson(folder);
        }
        if (json["attentionColumn"] is not null) return changed;
        var columns = Load(folder).Columns;
        if (columns.Count > 0 && AttentionColumn.Find(columns) is null)
        {
            AddColumn(folder, AttentionName, columns.Count >= 2 ? columns.Count - 1 : null);
            json = ReadJson(folder);
        }
        json["attentionColumn"] = true;
        WriteJson(folder, json);
        return true;
    }

    /// <summary>Make a new, empty board in a project's boards folder, in Tatty's format. It takes the prefix
    /// of the boards already there (so IDs stay unique across them; "T" if there are none) unless given one,
    /// and the columns given (To Do, In Progress, Done by default). Returns its folder.</summary>
    public static string CreateBoard(string boardsFolder, string name, IEnumerable<string>? columns = null, string? prefix = null)
    {
        name = Regex.Replace(name.Replace('\n', ' ').Replace('\r', ' '), @"\s+", " ").Trim();
        if (name.Length == 0) throw new ArgumentException("A board needs a name.", nameof(name));
        if (FileTitle(name) != name || name.StartsWith('.'))
            throw new ArgumentException("A board's name is its folder's name: no / \\ : * ? \" < > |, and not starting with a dot.", nameof(name));
        Directory.CreateDirectory(boardsFolder);
        var folder = Path.Combine(boardsFolder, name);
        if (Directory.Exists(folder)) throw new ArgumentException($"There is already a board or folder called {name}.", nameof(name));
        var cols = (columns ?? DefaultColumns).Select(c => Regex.Replace(c, @"\s+", " ").Trim()).Where(c => c.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cols.Any(c => c.Equals("Backlog", StringComparison.OrdinalIgnoreCase) || c.Equals("Completed", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Backlog and Completed are always there; they can't be columns too.", nameof(columns));
        prefix = prefix?.Trim().ToUpperInvariant() is { Length: > 0 } given ? given
            : List(boardsFolder).Select(b => { try { return (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(boardsFolder, b, "board.json")))?["prefix"]; } catch (Exception) { return null; } })
                .FirstOrDefault(p => p is { Length: > 0 }) ?? "T";
        if (!Regex.IsMatch(prefix, "^[A-Z][A-Z0-9]*$")) throw new ArgumentException("A prefix is letters and digits, starting with a letter.", nameof(prefix));
        Directory.CreateDirectory(Path.Combine(folder, "items"));
        var json = new JsonObject
        {
            ["columns"] = new JsonArray(cols.Select((c, i) => (JsonNode)new JsonObject { ["id"] = $"c{i + 1}", ["name"] = c }).ToArray()),
            ["prefix"] = prefix,
            ["version"] = 1,
            ["nextId"] = NextId(boardsFolder, prefix),
            ["order"] = new JsonObject { [Board.Backlog] = new JsonArray() },
        };
        if (InSyncedDarg(boardsFolder)) { json.Remove("nextId"); json.Remove("order"); } // never written in a synced .darg (MER-0001, MER-0003)
        File.WriteAllText(Path.Combine(folder, "board.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        return folder;
    }

    /// <summary>Move a card to another board, keeping its ID and file: it joins the end of the other board's list (a Rank
    /// after its last card, MER-0003) in the column of the same name if there is one, else the backlog (Completed stays
    /// Completed). The other board's nextId is brought up to <see cref="NextId"/> for its prefix and both boards' order
    /// mirrors follow, except in a synced .darg (MER-0001, MER-0003). Returns the card as moved.</summary>
    public static Card Transfer(string fromFolder, string toFolder, string cardId)
    {
        if (string.Equals(Path.GetFullPath(fromFolder).TrimEnd('\\', '/'), Path.GetFullPath(toFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("That is the board it's on.", nameof(toFolder));
        var card = ReadCards(fromFolder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        if (ReadCards(toFolder).Any(c => c.Id == cardId))
            throw new ArgumentException($"The other board already has a card {cardId}.", nameof(cardId));
        var toPath = Path.Combine(toFolder, "board.json");
        var to = JsonNode.Parse(File.ReadAllText(toPath))!.AsObject();
        var columns = (to["columns"] as JsonArray ?? [])
            .Select(c => new Column((string?)c?["id"] ?? "", (string?)c?["name"] ?? "")).Where(c => c.Id != "").ToList();
        var place = PlaceOf(card.Status, columns);
        if (place == Board.Unsorted) place = Board.Backlog;

        var items = Path.Combine(toFolder, "items");
        Directory.CreateDirectory(items);
        var target = Path.Combine(items, card.File);
        if (File.Exists(target)) throw new ArgumentException($"The other board already has a file {card.File}.", nameof(cardId));
        DargSync.Deleting(Path.Combine(fromFolder, "items", card.File));
        File.Move(Path.Combine(fromFolder, "items", card.File), target);
        if (place == Board.Backlog && !card.Status.Equals("backlog", StringComparison.OrdinalIgnoreCase))
        {
            var raw = File.ReadAllText(target);
            var crlf = raw.Contains("\r\n");
            var text = StampMoved(SetField(raw.Replace("\r\n", "\n"), "Status", "Backlog"), DateTime.Now);
            File.WriteAllText(target, crlf ? text.Replace("\n", "\r\n") : text, new UTF8Encoding(false));
        }

        MirrorOrder(fromFolder, ReadJson(fromFolder), [cardId], new Dictionary<string, List<string>>());

        // a Rank after the target list's last card (MER-0003): the one it had on the other board means nothing here
        var landed = Load(toFolder).Lists[place];
        var moved = landed.First(c => c.Id == cardId && c.File == card.File);
        var ids = PlaceInList(toFolder, landed, [moved], landed.Count);
        var prefix = (string?)to["prefix"] is { Length: > 0 } p ? p : "T";
        if (!InSyncedDarg(toFolder)) // kept current as a mirror, never lowered; a synced .darg's isn't written (MER-0001)
        {
            to["nextId"] = Math.Max((int?)to["nextId"] ?? 1, NextId(BoardsFolderOf(toFolder), prefix));
            WriteJson(toFolder, to);
        }
        MirrorOrder(toFolder, to, [cardId], new Dictionary<string, List<string>> { [place] = ids });
        return ReadCards(toFolder).First(c => c.Id == cardId);
    }

    /// <summary>Delete a card the way Tatty does: its file moves into the board's .deleted folder (out of
    /// the way, never gone; Obsidian ignores dot folders). board.json isn't touched (MER-0003): an id in its order that
    /// names no card is passed over.</summary>
    public static void Delete(string folder, string cardId)
    {
        var card = ReadCards(folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var bin = Path.Combine(folder, ".deleted");
        Directory.CreateDirectory(bin);
        DargSync.Deleting(Path.Combine(folder, "items", card.File));
        File.Move(Path.Combine(folder, "items", card.File), Path.Combine(bin, card.File), overwrite: true);
    }

    /// <summary>Change a card's title, description, labels, priority or type (null leaves one as it is). The
    /// rest of the file, sections Darg doesn't edit included, stays as written. A new title renames
    /// the file to match, as Tatty does. Returns the card as saved.</summary>
    public static Card Update(string folder, string cardId, string? title = null, string? description = null,
        IEnumerable<string>? labels = null, string? priority = null, string? type = null)
    {
        var card = ReadCards(folder).FirstOrDefault(c => c.Id == cardId)
                   ?? throw new ArgumentException($"No card {cardId} on this board.", nameof(cardId));
        var path = Path.Combine(folder, "items", card.File);
        var raw = File.ReadAllText(path);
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
            else // a card written without a Type line gets one after Priority (or Status)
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
        File.WriteAllText(path, crlf ? text.Replace("\n", "\r\n") : text, new UTF8Encoding(false));
        var file = card.File;
        if (title is not null && title != card.Title)
        {
            var wanted = $"{cardId} - {FileTitle(title)}.md";
            var to = Path.Combine(folder, "items", wanted);
            if (wanted != card.File && !File.Exists(to)) { DargSync.Deleting(path); File.Move(path, to); file = wanted; }
        }
        return Parse(text, file)!;
    }

    /// <summary>A title as it goes in a file name, as Tatty does it: slashes become spaces, characters a
    /// file name can't hold go, and it's cut to 60 characters.</summary>
    public static string FileTitle(string title)
    {
        var s = title.Replace('/', ' ').Replace('\\', ' ');
        s = Regex.Replace(s, @"[<>:""|?*\x00-\x1f]", "");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length > 60) s = s[..60];
        s = s.TrimEnd(' ', '.');
        // a title ending ".mine" would make the file look like a sync conflict's copy, which every reader skips
        return MineCopy.OutOfTheWay(s);
    }

    static string SetField(string text, string name, string value)
    {
        var line = new Regex($@"^- \*\*{Regex.Escape(name)}:\*\*[^\n]*$", RegexOptions.Multiline);
        var repl = value.Length > 0 ? $"- **{name}:** {value}" : $"- **{name}:**";
        return line.IsMatch(text) ? line.Replace(text, repl, 1) : text;
    }
}
