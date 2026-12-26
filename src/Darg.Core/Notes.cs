using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Darg.Core.Boards;

public sealed record Note(string Id, string Text, string Column, string Colour, IReadOnlyList<string> Tags,
    string Created, string Ticket, string Image = "")
{
    public string FirstLine => Text.Split('\n', 2)[0].Trim();
}

public static class NoteStore
{
    public static readonly string[] DefaultColumns = ["Loose", "Thinking about", "Parked"];
    public static readonly string[] Colours = ["yellow", "pink", "blue", "green", "orange"];

    public const double DefaultWidth = 250, MinWidth = 160, MaxWidth = 560;

    public static double ColumnWidth(string folder, IFileStore files)
    {
        try
        {
            var path = Path.Combine(folder, "wall.json");
            if (files.Exists(path) && JsonNode.Parse(files.ReadAllText(path))?["width"] is JsonValue v && v.TryGetValue<double>(out var w))
                return Math.Clamp(w, MinWidth, MaxWidth);
        }
        catch (Exception e) when (e is JsonException or IOException or FormatException or InvalidOperationException) { }
        return DefaultWidth;
    }

    public static void SetColumnWidth(string folder, double width, IFileStore files)
    {
        files.CreateDirectory(folder);
        var path = Path.Combine(folder, "wall.json");
        JsonObject json;
        try { json = files.Exists(path) ? JsonNode.Parse(files.ReadAllText(path)) as JsonObject ?? new() : new(); }
        catch (JsonException) { json = new(); }
        json["width"] = Math.Round(Math.Clamp(width, MinWidth, MaxWidth));
        files.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    public static IReadOnlyList<string> Columns(string folder, IFileStore files)
    {
        var path = Path.Combine(folder, "wall.json");
        if (!files.Exists(path)) return DefaultColumns;
        var cols = (JsonNode.Parse(files.ReadAllText(path))?["columns"] as JsonArray)?.Select(c => (string?)c).OfType<string>().ToList();
        return cols is { Count: > 0 } ? cols : DefaultColumns;
    }

    public static void SetColumns(string folder, IReadOnlyList<string> columns, IFileStore files)
    {
        var names = columns.Select(CleanName).ToList();
        if (names.Count == 0) throw new InvalidOperationException("The wall needs at least one column.");
        for (var i = 0; i < names.Count; i++)
        {
            CheckName(names[i]);
            if (names.Take(i).Contains(names[i], StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"There's already a column called {names[i]}.");
        }
        files.CreateDirectory(folder);
        var path = Path.Combine(folder, "wall.json");
        JsonObject json;
        try { json = files.Exists(path) ? JsonNode.Parse(files.ReadAllText(path)) as JsonObject ?? new() : new(); }
        catch (JsonException) { json = new(); }
        json["columns"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        files.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    static string CleanName(string name) => System.Text.RegularExpressions.Regex.Replace(name ?? "", @"\s+", " ").Trim();

    static void CheckName(string name)
    {
        if (name.Length == 0) throw new InvalidOperationException("A column needs a name.");
        if (name.Equals(Ticketed, StringComparison.OrdinalIgnoreCase) || name.Equals("Archive", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{name} is kept for notes with tickets; pick another name.");
    }

    public static string AddColumn(string folder, IFileStore files, string? name = null, int? at = null)
    {
        var cols = Columns(folder, files).ToList();
        if (name is null)
        {
            name = "New column";
            for (var n = 2; cols.Contains(name, StringComparer.OrdinalIgnoreCase); n++) name = $"New column {n}";
        }
        name = CleanName(name);
        cols.Insert(Math.Clamp(at ?? cols.Count, 0, cols.Count), name);
        SetColumns(folder, cols, files);
        return name;
    }

    public static void RenameColumn(string folder, string from, string to, IFileStore files)
    {
        to = CleanName(to);
        CheckName(to);
        var cols = Columns(folder, files).ToList();
        var i = cols.FindIndex(c => c.Equals(from, StringComparison.OrdinalIgnoreCase));
        if (cols.Where((c, j) => j != i).Contains(to, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"There's already a column called {to}.");
        if (i >= 0) cols[i] = to; else cols.Add(to);
        SetColumns(folder, cols, files);
        MoveNotes(folder, from, to, files);
    }

    public static int RemoveColumn(string folder, string name, IFileStore files)
    {
        var cols = Columns(folder, files).Where(c => !c.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (cols.Count == 0) throw new InvalidOperationException("The wall needs at least one column.");
        SetColumns(folder, cols, files);
        return MoveNotes(folder, name, cols[0], files);
    }

    public static void ShiftColumn(string folder, string name, int by, IFileStore files)
    {
        var cols = Columns(folder, files).ToList();
        var i = cols.FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        var j = i + by;
        if (i < 0 || j < 0 || j >= cols.Count) return;
        (cols[i], cols[j]) = (cols[j], cols[i]);
        SetColumns(folder, cols, files);
    }

    public static void MoveColumn(string folder, string name, string? before, IFileStore files)
    {
        var cols = Columns(folder, files).ToList();
        var i = cols.FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return;
        var col = cols[i];
        cols.RemoveAt(i);
        var j = before is null ? -1 : cols.FindIndex(c => c.Equals(before, StringComparison.OrdinalIgnoreCase));
        if (j < 0) cols.Add(col); else cols.Insert(j, col);
        SetColumns(folder, cols, files);
    }

    static int MoveNotes(string folder, string from, string to, IFileStore files)
    {
        var moved = 0;
        foreach (var (dir, notes) in new[] { (folder, List(folder, files)), (ArchiveFolder(folder), Archived(folder, files)) })
            foreach (var n in notes.Where(n => n.Column.Equals(from, StringComparison.OrdinalIgnoreCase)))
            {
                Save(dir, n with { Column = to }, files);
                if (dir == folder && n.Ticket.Length == 0) moved++;
            }
        return moved;
    }

    public static List<Note> List(string folder, IFileStore files)
    {
        FileReads.Note("notes", folder);
        if (!files.DirectoryExists(folder)) return [];
        var notes = new List<Note>();
        foreach (var f in files.Files(folder, "*.md"))
            if (!MineCopy.Is(f) && Parse(files.ReadAllText(f), Path.GetFileNameWithoutExtension(f)) is { } n) notes.Add(n);
        return Sorted(notes);
    }

    static List<Note> Sorted(IEnumerable<Note> notes) =>
        notes.OrderByDescending(n => n.Created, StringComparer.Ordinal).ThenByDescending(n => n.Id, StringComparer.Ordinal).ToList();

    public static Note? Parse(string text, string id)
    {
        text = text.Replace("\r\n", "\n");
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var body = text;
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                foreach (var line in text[4..end].Split('\n'))
                {
                    var colon = line.IndexOf(':');
                    if (colon > 0) fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
                body = text[(end + 4)..].TrimStart('\n');
            }
        }
        var tags = fields.GetValueOrDefault("tags", "").Trim('[', ']')
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => t.TrimStart('#')).ToList();
        return new Note(id, body.TrimEnd(), fields.GetValueOrDefault("column", DefaultColumns[0]),
            fields.GetValueOrDefault("colour", "yellow"), tags, fields.GetValueOrDefault("created", ""), fields.GetValueOrDefault("ticket", ""), fields.GetValueOrDefault("image", ""));
    }

    public static string Render(Note n)
    {
        var sb = new StringBuilder("---\n");
        sb.Append(CultureInfo.InvariantCulture, $"column: {n.Column}\ncolour: {n.Colour}\n");
        if (n.Tags.Count > 0) sb.Append(CultureInfo.InvariantCulture, $"tags: [{string.Join(", ", n.Tags)}]\n");
        sb.Append(CultureInfo.InvariantCulture, $"created: {n.Created}\n");
        if (n.Ticket.Length > 0) sb.Append(CultureInfo.InvariantCulture, $"ticket: {n.Ticket}\n");
        if (n.Image.Length > 0) sb.Append(CultureInfo.InvariantCulture, $"image: {n.Image}\n");
        sb.Append("---\n").Append(n.Text.Trim()).Append('\n');
        return sb.ToString();
    }

    public static string NewId(TimeProvider? time = null) => $"{(time ?? TimeProvider.System).GetLocalNow():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}";

    public static Note Save(string folder, Note note, IFileStore files, TimeProvider? time = null)
    {
        if (note.Created.Length == 0) note = note with { Created = (time ?? TimeProvider.System).GetLocalNow().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
        files.WriteAllText(Path.Combine(folder, note.Id + ".md"), Render(note));
        return note;
    }

    public static void Delete(string folder, string id, IFileStore files)
    {
        var from = Path.Combine(folder, id + ".md");
        if (!files.Exists(from)) return;
        var bin = Path.Combine(folder, ".deleted");
        files.CreateDirectory(bin);
        DargSync.Deleting(from);
        files.Move(from, Path.Combine(bin, id + ".md"), overwrite: true);
    }

    public const int TitleMax = 70;
    const int SentenceMax = 90;
    static readonly Regex SentenceEnd = new(@"(?<!\b(?:e\.g|i\.e|etc|vs|eg|ie))([.?!])\s+(?=\S)", RegexOptions.IgnoreCase);

    public static (string Title, string Body) TicketText(string text)
    {
        text = text.Replace("\r\n", "\n").Trim();
        var cut = text.IndexOf('\n');
        var first = (cut < 0 ? text : text[..cut]).Trim();
        var rest = cut < 0 ? "" : text[(cut + 1)..].Trim();
        if (first.Length <= TitleMax) return (first, rest);
        static string Join(string a, string b) => b.Length == 0 ? a : a + "\n\n" + b;
        foreach (Match m in SentenceEnd.Matches(first))
        {
            var sentence = first[..m.Index].Trim();
            if (sentence.Length > SentenceMax) break;
            if (sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2) continue;
            var title = m.Groups[1].Value == "." ? sentence : sentence + m.Groups[1].Value;
            return (title, Join(first[(m.Index + m.Length)..].Trim(), rest));
        }
        var space = first.LastIndexOf(' ', TitleMax);
        var words = (space > TitleMax / 2 ? first[..space] : first[..TitleMax]).TrimEnd(' ', ',', ';', ':', '-');
        return (words + "…", Join(first, rest));
    }

    public static (Note Note, Card Card) MakeTicket(string folder, Note note, string boardFolder, IFileStore files)
    {
        var (title, rest) = TicketText(note.Text);
        var desc = (rest.Length > 0 ? rest + "\n\n" : "") + $"From a note on the wall ({note.Id}).";
        if (note.Image.Length > 0 && Pictures.Resolve(folder, note.Image) is { } pic && files.Exists(pic))
            desc += $"\n\n![]({Pictures.Add(boardFolder, pic, files)})";
        var card = BoardStore.Create(files, boardFolder, title, desc, note.Tags, type: CardTypes.Guess(note.Text, note.Tags));
        return (Save(folder, note with { Ticket = card.Id }, files), card);
    }

    public const string Ticketed = "Ticketed";

    public static string ArchiveFolder(string folder) => Path.Combine(folder, "archive");

    public static List<Note> Archived(string folder, IFileStore files) => List(ArchiveFolder(folder), files);

    public static List<string> RenumberTicket(string folder, string from, string to, IFileStore files)
    {
        var changed = new List<string>();
        foreach (var dir in new[] { folder, ArchiveFolder(folder) }.Where(files.DirectoryExists))
            foreach (var f in files.Files(dir, "*.md"))
                if (!MineCopy.Is(f) && CardRenumber.ReplaceIn(files, f, from, to)) changed.Add(f);
        return changed;
    }

    public static Dictionary<string, string> TicketStatuses(string? boardsFolder, IFileStore files, IEnumerable<string>? ids = null)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (boardsFolder is null) return map;
        FileReads.Note("ticket statuses", boardsFolder);
        if (ids is null)
        {
            foreach (var board in BoardStore.List(files, boardsFolder))
                foreach (var card in BoardStore.ReadCards(files, Path.Combine(boardsFolder, board)))
                    map.TryAdd(card.Id, card.Status);
            return map;
        }
        var wanted = new HashSet<string>(ids.Where(i => i.Length > 0), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return map;
        var unnamed = new List<string>();
        foreach (var board in BoardStore.List(files, boardsFolder))
        {
            var items = Path.Combine(boardsFolder, board, "items");
            if (!files.DirectoryExists(items)) continue;
            foreach (var file in files.Files(items, "*.md"))
            {
                if (MineCopy.Is(file)) continue;
                var id = CardFileId(Path.GetFileName(file));
                if (id is null) unnamed.Add(file);
                else if (wanted.Contains(id) && !map.ContainsKey(id) && ReadCard(file, files) is { } card) map.TryAdd(card.Id, card.Status);
            }
        }
        if (wanted.Any(w => !map.ContainsKey(w)))
            foreach (var file in unnamed)
                if (ReadCard(file, files) is { } card && wanted.Contains(card.Id)) map.TryAdd(card.Id, card.Status);
        return map;
    }

    static Card? ReadCard(string file, IFileStore files)
    {
        try { return BoardStore.Parse(files.ReadAllText(file), Path.GetFileName(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static readonly Regex CardFileName = new(@"^([A-Z][A-Z0-9]*-\d+)(?: - .*)?\.md$", RegexOptions.IgnoreCase);

    public static string? CardFileId(string fileName) => CardFileName.Match(fileName) is { Success: true } m ? m.Groups[1].Value : null;

    public static bool IsCompleted(string status) =>
        BoardStore.PlaceOf(status, []) == Board.Completed || status.Trim().Equals("Done", StringComparison.OrdinalIgnoreCase);

    public static (int Archived, int Restored) SyncArchive(string folder, IReadOnlyDictionary<string, string> statuses, IFileStore files)
    {
        var (archived, restored, _, _) = SyncArchive(folder, statuses, List(folder, files), Archived(folder, files), files);
        return (archived, restored);
    }

    static (int Archived, int Restored, List<Note> Notes, List<Note> Archive) SyncArchive(string folder,
        IReadOnlyDictionary<string, string> statuses, List<Note> notes, List<Note> archive, IFileStore files)
    {
        var archiveFolder = ArchiveFolder(folder);
        var toArchive = notes.Where(n => n.Ticket.Length > 0 && statuses.TryGetValue(n.Ticket, out var s) && IsCompleted(s)).ToList();
        var toWall = archive.Where(n => n.Ticket.Length > 0 && statuses.TryGetValue(n.Ticket, out var s) && !IsCompleted(s)).ToList();
        DargSync.Deleting(toArchive.Select(n => Path.Combine(folder, n.Id + ".md")).Concat(toWall.Select(n => Path.Combine(archiveFolder, n.Id + ".md"))));
        foreach (var n in toArchive)
        {
            files.CreateDirectory(archiveFolder);
            files.Move(Path.Combine(folder, n.Id + ".md"), Path.Combine(archiveFolder, n.Id + ".md"), overwrite: true);
        }
        foreach (var n in toWall)
            files.Move(Path.Combine(archiveFolder, n.Id + ".md"), Path.Combine(folder, n.Id + ".md"), overwrite: true);
        if (toArchive.Count + toWall.Count == 0) return (0, 0, notes, archive);
        return (toArchive.Count, toWall.Count, Sorted(notes.Except(toArchive).Concat(toWall)), Sorted(archive.Except(toWall).Concat(toArchive)));
    }

    public static WallRead ReadWall(string folder, string? boardsFolder, IFileStore files)
    {
        var notes = List(folder, files);
        var archive = Archived(folder, files);
        var statuses = TicketStatuses(boardsFolder, files, notes.Concat(archive).Select(n => n.Ticket));
        var (archived, restored, wall, archiveNow) = SyncArchive(folder, statuses, notes, archive, files);
        return new WallRead(wall, archiveNow, Columns(folder, files), ColumnWidth(folder, files), statuses, archived, restored);
    }

    public static List<Card> MakeTickets(string folder, IEnumerable<Note> notes, string boardFolder, IFileStore files) =>
        notes.Where(n => n.Ticket.Length == 0 && n.Text.Trim().Length > 0)
            .OrderBy(n => n.Created, StringComparer.Ordinal).ThenBy(n => n.Id, StringComparer.Ordinal)
            .Select(n => MakeTicket(folder, n, boardFolder, files).Card).ToList();

    public static string? OrganisePrompt(string folder, IReadOnlyList<Note> notes, IReadOnlyList<string> columns, IFileStore files)
    {
        var mine = notes.Where(n => n.Ticket.Length == 0).ToList();
        if (mine.Count == 0) return null;
        var tags = List(folder, files).SelectMany(n => n.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Organise the notes wall: {mine.Count} post-it{(mine.Count == 1 ? "" : "s")} in {folder}. Philip pressed Organise, so you may change all of these files without asking; touch no other note.");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Columns on the wall, in order: {string.Join(", ", columns.Select(c => $"\"{c}\""))}. The first is where new notes land.");
        sb.AppendLine(tags.Count > 0 ? $"Tags already in use: {string.Join(", ", tags)}." : "No tags are in use yet.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Colours: {string.Join(", ", Colours)}.");
        sb.AppendLine();
        sb.AppendLine("For each note, edit only its properties (column, colour, tags), never its text:");
        sb.AppendLine("- column: the one that fits what the note is. Leave it where it is if nothing fits better. If several notes clearly form a group no column fits, you may add up to two columns to wall.json ({\"columns\": [every column, in order]}); keep the existing ones and their order, and never name one Ticketed or Archive.");
        sb.AppendLine("- tags: one to three short lowercase tags, reusing the ones in use where they fit. Keep tags a note already has unless they're plainly wrong.");
        sb.AppendLine("- colour: one colour per theme, the same theme the same colour across the wall. A note that isn't yellow was coloured by Philip: keep it, and let it hint at what that colour means.");
        sb.AppendLine("Don't delete, merge or make tickets. If two notes look like the same thought, say which in your reply.");
        sb.AppendLine();
        sb.AppendLine("The notes:");
        foreach (var n in mine)
        {
            var text = n.Text.Replace("\r", "").Replace("\n", " / ");
            if (text.Length > 300) text = text[..300] + "…";
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {n.Id}.md [{n.Column}; {n.Colour}{(n.Tags.Count > 0 ? "; " + string.Join(", ", n.Tags) : "")}]: {text}");
        }
        sb.AppendLine();
        sb.Append("When done, reply in a few lines: what went where (by theme, not note by note), any new columns or tags, and any duplicates.");
        return sb.ToString();
    }
}

public sealed record WallRead(List<Note> Notes, List<Note> Archived, IReadOnlyList<string> Columns, double Width,
    Dictionary<string, string> Statuses, int ArchivedNow, int Restored)
{
    public HashSet<string> Tickets() =>
        new(Notes.Concat(Archived).Select(n => n.Ticket).Where(t => t.Length > 0), StringComparer.OrdinalIgnoreCase);
}
