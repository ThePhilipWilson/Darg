using System.Collections.ObjectModel;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The notes wall: post-its in columns, filtered by text, tag and colour, edited in a side
/// panel, kept live from disk (a note written in Obsidian shows up here). Ctrl- or Shift-click picks
/// notes (after the first, a plain click picks too); picked notes can be made tickets in one go.</summary>
public partial class NotesViewModel : ObservableObject, IDisposable
{
    /// <summary>What starts the claude of Haiku's ticket titles (WOR-0492); null: the real one.</summary>
    public IAgentLauncher? Launcher { get; set; }

    /// <summary>A note's picture decoded to a width, or null when it has none or the file is missing or isn't an image.</summary>
    public static Bitmap? LoadPicture(string folder, string image, int width)
    {
        try
        {
            if (Pictures.Resolve(folder, image) is not { } path || !File.Exists(path)) return null;
            using var f = File.OpenRead(path);
            return Bitmap.DecodeToWidth(f, width);
        }
        catch (Exception) { return null; }
    }

    static readonly Dictionary<string, Color> Paper = new(StringComparer.OrdinalIgnoreCase)
    {
        ["yellow"] = Color.Parse("#f2dd7a"), ["pink"] = Color.Parse("#f2a7c3"), ["blue"] = Color.Parse("#9fd0f2"),
        ["green"] = Color.Parse("#b6e3a0"), ["orange"] = Color.Parse("#f5bf86"),
    };
    public static IBrush BrushFor(string colour) => new SolidColorBrush(ColourOf(colour));
    static Color ColourOf(string colour) => Paper.GetValueOrDefault(colour, Paper["yellow"]);

    /// <summary>A post-it's paper as light falls on it: a touch darker along the glued strip at the top,
    /// lightest across the middle, and shaded again at the bottom where the paper curls off the wall.</summary>
    public static IBrush PaperFor(string colour) => Shaded(ColourOf(colour), (0, 0.93), (0.1, 0.98), (0.45, 1.03), (0.82, 1), (1, 0.9));

    /// <summary>A polaroid's card: off-white, with the faintest fall of light from top to bottom.</summary>
    public static readonly IBrush PolaroidCard = Shaded(Color.Parse("#f6f3ea"), (0, 1.02), (1, 0.95));

    /// <summary>The strip of tape holding a polaroid up, in the note's colour and letting the card show through.</summary>
    public static IBrush TapeFor(string colour) => new SolidColorBrush(ColourOf(colour), 0.78);

    static IBrush Shaded(Color c, params (double At, double By)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new(0, 0, Avalonia.RelativeUnit.Relative), EndPoint = new(0, 1, Avalonia.RelativeUnit.Relative) };
        foreach (var (at, by) in stops) brush.GradientStops.Add(new GradientStop(Scale(c, by), at));
        return brush;
    }

    /// <summary>A colour made lighter (above 1) or darker (below 1), each channel kept in range.</summary>
    static Color Scale(Color c, double by)
    {
        byte Ch(byte v) => (byte)Math.Clamp(by >= 1 ? v + (255 - v) * (by - 1) * 4 : v * by, 0, 255);
        return Color.FromArgb(c.A, Ch(c.R), Ch(c.G), Ch(c.B));
    }

    readonly IFileWatcher? _watch, _watchBoards, _watchWall;
    readonly DispatcherTimer _debounce;
    readonly BackgroundRead<WallRead> _read;
    /// <summary>The card IDs the notes are ticketed to, as last read: the board watcher (on its own thread)
    /// reloads only for a change to one of those cards' files (WOR-0231: every board change reloaded the wall).</summary>
    volatile HashSet<string> _tickets = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The width wall.json holds, as last read or saved, so a change of width reads no file to compare.</summary>
    double _savedWidth = NoteStore.DefaultWidth;
    List<Note> _all = [];
    List<Note> _archived = [];
    /// <summary>Every ticket's Status, by card ID, read from the project's boards on each reload.</summary>
    Dictionary<string, string> _statuses = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Picked note ids. Only ever notes that are showing: a filter that hides one unpicks it, so
    /// a batch never touches a note you can't see.</summary>
    readonly HashSet<string> _picked = [];
    /// <summary>What was just done ("Made 3 tickets…"): it stays in the status line through the reload the
    /// file watcher does a moment later, until the filter changes or a note is picked.</summary>
    string? _notice;

    public string Folder { get; }
    /// <summary>The project's boards folder, where the notes' tickets are looked up (null when there's none).</summary>
    public string? Boards { get; }
    /// <summary>Set by the project: the board folder a note's ticket goes to (null when there's none).</summary>
    public Func<string?>? TicketBoard { get; set; }
    /// <summary>How tickets are made (AUT-0005): the project's, which syncs before and after.</summary>
    public CardMaking CardMaking { get; set; }
    /// <summary>Set by the project: show a card on the board by its ID.</summary>
    public Action<string>? OpenTicket { get; set; }
    public ObservableCollection<NoteColumn> Columns { get; } = [];
    public ObservableCollection<LabelChip> Tags { get; } = [];
    public ObservableCollection<LabelChip> Colours { get; } = [];
    public IReadOnlyList<string> ColumnNames { get; private set; } = NoteStore.DefaultColumns;
    public IReadOnlyList<ColourChoice> ColourChoices { get; }

    [ObservableProperty] public partial string Filter { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    /// <summary>Width of a wall column and its post-its; kept in wall.json, saved a moment after the slider stops.</summary>
    [ObservableProperty] public partial double ColumnWidth { get; set; } = NoteStore.DefaultWidth;
    DispatcherTimer? _widthSave;
    partial void OnColumnWidthChanged(double value)
    {
        if (Math.Abs(value - _savedWidth) < 0.5) return;
        _widthSave ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
        {
            _widthSave!.Stop();
            try { NoteStore.SetColumnWidth(Folder, ColumnWidth, FileStore); _savedWidth = ColumnWidth; }
            catch (Exception e) { Status = $"Couldn't save the width: {e.Message}"; }
        });
        _widthSave.Stop(); _widthSave.Start();
    }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEditing))] public partial NoteEditor? Editor { get; set; }
    public bool IsEditing => Editor is not null;
    public int PickedCount => _picked.Count;
    public bool HasPicked => _picked.Count > 0;
    public string PickedText => _picked.Count == 1 ? "1 picked" : $"{_picked.Count} picked";
    /// <summary>"Make 3 tickets", counting only picked notes that don't have one yet.</summary>
    public string MakeTicketsText
    {
        get
        {
            var n = Shown().Count(v => v.IsPicked && !v.HasTicket);
            return n == 1 ? "Make 1 ticket" : $"Make {n} tickets";
        }
    }
    public bool CanMakeTickets => Shown().Any(v => v.IsPicked && !v.HasTicket);

    /// <summary>Show the archive (notes whose ticket is completed) as a last column.</summary>
    [ObservableProperty] public partial bool ShowArchive { get; set; }
    public string ArchiveText => ShowArchive ? "Hide archive" : $"Archive ({_archived.Count})";
    public bool HasArchive => _archived.Count > 0;
    /// <summary>The filesystem a note's pictures are kept through (WOR-0533); the app's composition hands it in.</summary>
    public IFileStore FileStore { get; }

    [RelayCommand] void ToggleArchive() => ShowArchive = !ShowArchive;

    readonly IUiThread _ui;

    public NotesViewModel(string folder, IFileStore fileStore, string? boards = null, IFileWatch? watch = null, IUiThread? ui = null)
    {

        _ui = ui ?? UiThreads.Real;
        FileStore = fileStore;
        CardMaking = new CardMaking(fileStore);
        Folder = folder;
        Boards = boards;
        ColourChoices = NoteStore.Colours.Select(c => new ColourChoice(c, BrushFor(c), new RelayCommand(() => { if (Editor is not null) Editor.Colour = c; }))).ToList();
        foreach (var c in NoteStore.Colours)
        {
            var chip = new LabelChip(c);
            chip.Changed += Apply;
            Colours.Add(chip);
        }
        _read = new(() => NoteStore.ReadWall(folder, boards, fileStore), Applied, e => Status = $"Couldn't read the notes: {e.Message}");
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); Changed(); });
        _ = Reload();
        try
        {
            Directory.CreateDirectory(folder);
            var files = watch ?? DiskFileWatch.Instance;
            _watch = files.Watch(folder, "*.md");
            void Poke(FileChange e) { StallWatch.Shared.Count("Watch.Notes"); _ui.Post(() => { _debounce.Stop(); _debounce.Start(); }); }
            _watch.Changed += Poke;
            // the columns: Fettle's Organise may add some, or wall.json may be edited by hand
            _watchWall = files.Watch(folder, "wall.json");
            _watchWall.Changed += Poke;
        }
        catch (Exception e) { _notice = $"Can't watch {folder}: {e.Message}"; }
        // a ticket moving on the board changes its note: completed sends the note to the archive
        try
        {
            if (boards is not null && Directory.Exists(boards))
            {
                _watchBoards = (watch ?? DiskFileWatch.Instance).Watch(boards, "*.md", subfolders: true);
                void Poke(FileChange e)
                {
                    StallWatch.Shared.Count("Watch.NotesBoards");
                    if (!TouchesTicket(e)) return;
                    _ui.Post(() => { _debounce.Stop(); _debounce.Start(); });
                }
                _watchBoards.Changed += Poke;
            }
        }
        catch (Exception e) { _notice = $"Can't watch {boards}: {e.Message}"; }
    }

    /// <summary>The project is closing (or letting go of its folders for a first sync, DAR-0006): stop watching. A watcher
    /// inside a folder stops that folder being renamed.</summary>
    public void Dispose() { _watch?.Dispose(); _watchWall?.Dispose(); _watchBoards?.Dispose(); _debounce.Stop(); _read.Dispose(); }

    /// <summary>Whether a change on the boards is to a card a note is ticketed to (or to a file not named for a
    /// card, which might be one): only then can the wall change.</summary>
    bool TouchesTicket(FileChange e)
    {
        var tickets = _tickets;
        bool Hit(string? name) => name is not null && (NoteStore.CardFileId(Path.GetFileName(name)) is not { } id || tickets.Contains(id));
        return Hit(e.Path) || Hit(e.OldPath);
    }

    partial void OnFilterChanged(string value) { _notice = null; Apply(); }
    partial void OnShowArchiveChanged(bool value) { OnPropertyChanged(nameof(ArchiveText)); Apply(); }

    /// <summary>The column whose header is being edited (a rename, or a remove waiting to be confirmed).
    /// While it is, reloads from disk wait, so a half-typed name isn't thrown away.</summary>
    NoteColumn? _held;
    bool _reloadWaiting;
    internal void Hold(NoteColumn column)
    {
        if (_held is not null && _held != column) { _held.IsRenaming = false; _held.ConfirmingRemove = false; }
        _held = column;
    }
    internal void Release()
    {
        _held = null;
        if (_reloadWaiting) _ = Reload();
    }
    void Changed()
    {
        if (_held is not null) _reloadWaiting = true; else _ = Reload();
    }

    /// <summary>Run a change to the wall's columns, then reload; a refusal (a bad name) shows on the column.
    /// False when refused; the task ends once the wall shows the change.</summary>
    async Task<bool> ChangeColumns(NoteColumn? column, Action change, string? notice = null)
    {
        try { change(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (column is not null) column.Error = e.Message; else Status = e.Message;
            return false;
        }
        _notice = notice;
        await Reload();
        return true;
    }

    internal Task RenameColumn(NoteColumn c, string name)
    {
        if (name.Trim() == c.Name) { c.CancelRenameCommand.Execute(null); return Task.CompletedTask; }
        return ChangeColumns(c, () => NoteStore.RenameColumn(Folder, c.Name, name, FileStore));
    }

    internal async Task RemoveColumn(NoteColumn c)
    {
        var moved = 0;
        if (!await ChangeColumns(c, () => moved = NoteStore.RemoveColumn(Folder, c.Name, FileStore))) return;
        if (_notice is null && moved > 0) { _notice = $"Removed {c.Name}; {(moved == 1 ? "its note is" : $"its {moved} notes are")} in {ColumnNames[0]}"; Apply(); }
    }

    internal Task ShiftColumn(NoteColumn c, int by) => ChangeColumns(c, () =>
    {
        // a column only notes name isn't on the wall yet: shifting it puts it there first
        if (!ColumnNames.Contains(c.Name, StringComparer.OrdinalIgnoreCase)) NoteStore.AddColumn(Folder, FileStore, c.Name);
        NoteStore.ShiftColumn(Folder, c.Name, by, FileStore);
    });

    /// <summary>Drag a column's header: it lands before <paramref name="before"/>, or last of the wall's own columns.</summary>
    internal Task DropColumn(NoteColumn c, NoteColumn? before) => ChangeColumns(c, () =>
    {
        if (!ColumnNames.Contains(c.Name, StringComparer.OrdinalIgnoreCase)) NoteStore.AddColumn(Folder, FileStore, c.Name);
        if (before is not null && !ColumnNames.Contains(before.Name, StringComparer.OrdinalIgnoreCase)) NoteStore.AddColumn(Folder, FileStore, before.Name);
        NoteStore.MoveColumn(Folder, c.Name, before?.Name, FileStore);
    });

    /// <summary>A new column at the end of the wall's own columns, its name open to type over.</summary>
    [RelayCommand]
    async Task AddColumn()
    {
        var name = "";
        if (!await ChangeColumns(null, () => name = NoteStore.AddColumn(Folder, FileStore))) return;
        Columns.FirstOrDefault(c => c.Name == name)?.StartRenameCommand.Execute(null);
    }

    /// <summary>Read the wall again: notes, archive, columns and the tickets' Statuses are read off the UI thread
    /// (WOR-0231) and shown in one go. The task ends once the wall shows what was on disk when it was called.</summary>
    public Task Reload()
    {
        if (_held is not null) { _held.IsRenaming = false; _held.ConfirmingRemove = false; _held = null; }
        _reloadWaiting = false;
        return _read.Run();
    }

    void Applied(WallRead read)
    {
        // a column header taken for editing while this was read: keep what's typed, and read again once it's let go
        if (_held is not null) { _reloadWaiting = true; return; }
        using var timing = StallWatch.Shared.Section("Notes.Reload");
        _statuses = read.Statuses;
        _tickets = read.Tickets();
        if (read.ArchivedNow + read.Restored > 0)
            _notice = (read.ArchivedNow, read.Restored) switch
            {
                (1, 0) => "A note's ticket is completed: moved the note to the archive",
                (var archived, 0) => $"{archived} notes' tickets are completed: moved them to the archive",
                (0, 1) =>"An archived note's ticket is open again: put it back on the wall",
                (0, var restored) => $"{restored} archived notes' tickets are open again: put them back on the wall",
                var (archived, restored) => $"Archived {archived} notes with completed tickets, put back {restored} reopened",
            };
        _all = read.Notes;
        _archived = read.Archived;
        ColumnNames = read.Columns;
        _savedWidth = read.Width;
        if (_widthSave is not { IsEnabled: true }) ColumnWidth = read.Width;
        if (_archived.Count == 0) ShowArchive = false;
        OnPropertyChanged(nameof(ArchiveText));
        OnPropertyChanged(nameof(HasArchive));
        var was = Tags.ToDictionary(t => t.Name, t => t.Mode, StringComparer.OrdinalIgnoreCase);
        foreach (var t in Tags) t.Changed -= Apply;
        Tags.Clear();
        foreach (var name in _all.SelectMany(n => n.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var chip = new LabelChip(name) { Mode = was.GetValueOrDefault(name) };
            chip.Changed += Apply;
            Tags.Add(chip);
        }
        Apply();
    }

    void Apply()
    {
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (anyTag, allTags) = LabelChip.Picked(Tags);
        var (anyColour, allColours) = LabelChip.Picked(Colours); // a note has one colour, so "must" two colours keeps none
        bool Keep(Note n) => LabelFilter.Matches(n.Tags, anyTag, allTags) && LabelFilter.Matches([n.Colour], anyColour, allColours)
                             && words.All(w => n.Text.Contains(w, StringComparison.OrdinalIgnoreCase));
        var names = ColumnNames.Where(c => !c.Equals(NoteStore.Ticketed, StringComparison.OrdinalIgnoreCase)).ToList();
        var loose = _all.Where(n => n.Ticket.Length == 0).ToList();
        // a note naming a column the wall doesn't have still shows, in a column of its own
        foreach (var extra in loose.Select(n => n.Column).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!names.Contains(extra, StringComparer.OrdinalIgnoreCase)) names.Add(extra);
        Columns.Clear();
        foreach (var name in names)
        {
            var i = ColumnNames.ToList().FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
            var all = loose.Count(n => n.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            Columns.Add(new NoteColumn(name, loose.Where(n => n.Column.Equals(name, StringComparison.OrdinalIgnoreCase) && Keep(n))
                .Select(n => new NoteViewModel(n, this) { IsPicked = _picked.Contains(n.Id) }))
            {
                Wall = this, All = all, CanShiftLeft = i != 0, CanShiftRight = i >= 0 && i < ColumnNames.Count - 1,
                CanRemove = i < 0 || ColumnNames.Count > 1,
            });
        }
        // a note with a ticket leaves its column for Ticketed, where it shows how far its ticket has got
        if (_all.Any(n => n.Ticket.Length > 0))
            Columns.Add(new NoteColumn(NoteStore.Ticketed, _all.Where(n => n.Ticket.Length > 0 && Keep(n))
                .Select(n => new NoteViewModel(n, this, _statuses.GetValueOrDefault(n.Ticket)) { IsPicked = _picked.Contains(n.Id) })));
        if (ShowArchive)
            Columns.Add(new NoteColumn("Archive", _archived.Where(Keep)
                .Select(n => new NoteViewModel(n, this, _statuses.GetValueOrDefault(n.Ticket)) { IsArchived = true }), isArchive: true));
        _picked.IntersectWith(Shown().Select(v => v.Id));
        PickedChanged();
        var shown = Shown().Count();
        Status = _notice ?? (shown == _all.Count ? $"{_all.Count} notes" : $"{shown} of {_all.Count} notes");
    }

    /// <summary>The notes on the wall, not counting the archive (its notes can't be picked or edited).</summary>
    IEnumerable<NoteViewModel> Shown() => Columns.Where(c => !c.IsArchive).SelectMany(c => c.Notes);

    /// <summary>A click on a post-it: with Ctrl or Shift held, or once anything is picked, it picks or
    /// unpicks the note; otherwise it opens the note to edit. An archived note opens its ticket.</summary>
    public void Click(NoteViewModel n, KeyModifiers keys)
    {
        if (n.IsArchived) { OpenTicket?.Invoke(n.Note.Ticket); return; }
        if (!HasPicked && (keys & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) == 0) { n.Edit(); return; }
        Editor = null;
        _notice = null;
        n.IsPicked = !n.IsPicked;
        if (n.IsPicked) _picked.Add(n.Id); else _picked.Remove(n.Id);
        PickedChanged();
    }

    void PickedChanged()
    {
        OnPropertyChanged(nameof(PickedCount));
        OnPropertyChanged(nameof(HasPicked));
        OnPropertyChanged(nameof(PickedText));
        OnPropertyChanged(nameof(MakeTicketsText));
        OnPropertyChanged(nameof(CanMakeTickets));
    }

    /// <summary>Pick every note showing (the filter decides what "all" is).</summary>
    [RelayCommand]
    void PickAll()
    {
        Editor = null;
        foreach (var v in Shown()) { v.IsPicked = true; _picked.Add(v.Id); }
        PickedChanged();
        _notice = null;
        Apply();
    }

    [RelayCommand]
    public void ClearPicked()
    {
        foreach (var v in Shown()) v.IsPicked = false;
        _picked.Clear();
        PickedChanged();
    }

    [RelayCommand]
    void MakeTickets()
    {
        var board = TicketBoard?.Invoke();
        if (board is null) { Status = "This project has no board to put tickets on."; return; }
        var notes = _all.Where(n => _picked.Contains(n.Id)).ToList();
        List<Card> cards;
        try { cards = NoteStore.MakeTickets(Folder, notes, board, FileStore); }
        catch (Exception e) { _notice = $"Stopped making tickets: {e.Message}"; _ = Reload(); return; }
        var texts = notes.ToDictionary(n => n.Id, n => n.Text);
        foreach (var n in NoteStore.List(Folder, FileStore))
            if (cards.FirstOrDefault(c => c.Id == n.Ticket) is { } card && texts.TryGetValue(n.Id, out var text))
                Retitle(board, card, text);
        _picked.Clear();
        _notice = cards.Count switch
        {
            0 => "Those notes already have tickets.",
            1 => $"Made {cards[0].Id}: {cards[0].Title}",
            _ => $"Made {cards.Count} tickets: {cards[0].Id} to {cards[^1].Id}",
        };
        _ = Reload();
    }

    /// <summary>Haiku retitles a card just made from a note, in the background (<see cref="TicketTitle"/>); the
    /// board and wall follow the file change. Then <see cref="Ticketed"/> hears of it.</summary>
    public void Retitle(string board, Card card, string noteText) =>
        Ticketed?.Invoke(board, card.Id, TicketTitle.Retitle(FileStore, board, card.Id, card.Title, noteText, launcher: Launcher));

    /// <summary>Set by the app: a ticket was made on this board, with the task retitling it (the board's story
    /// placement waits for that, WOR-0087).</summary>
    public Action<string, string, Task>? Ticketed { get; set; }

    /// <summary>Set by the app: hand Fettle a job (the words shown in its chat, the full message). False
    /// when Fettle is busy and nothing was sent.</summary>
    public Func<string, string, bool>? Organise { get; set; }

    /// <summary>Fettle sorts the loose notes showing (the filter decides what "all" is; picked notes, if
    /// any, narrow it to those) into columns, with tags and colours. It edits the files; the wall follows.</summary>
    [RelayCommand]
    void OrganiseAll()
    {
        if (Organise is null) { Status = "Fettle isn't here to organise the notes."; return; }
        var shown = Shown().Where(v => !v.HasTicket && (!HasPicked || v.IsPicked)).Select(v => v.Note).ToList();
        var prompt = NoteStore.OrganisePrompt(Folder, shown, ColumnNames.Where(c => !c.Equals(NoteStore.Ticketed, StringComparison.OrdinalIgnoreCase)).ToList(), FileStore);
        if (prompt is null) { Status = "No loose notes to organise (notes with tickets stay as they are)."; return; }
        var what = HasPicked ? $"the {shown.Count} picked notes" : shown.Count == _all.Count(n => n.Ticket.Length == 0) ? "all the notes" : $"the {shown.Count} notes showing";
        if (!Organise($"Organise {what}", prompt)) { Status = "Fettle is busy with something else: try again when it's done."; return; }
        Editor = null;
        ClearPicked();
        _notice = $"Asked Fettle to organise {what}: its box says how it went";
        Apply();
    }

    [RelayCommand] void NewNote() => Editor = new NoteEditor(this, null);
    public void Edit(Note n) => Editor = new NoteEditor(this, n);

    /// <summary>What a drag of this note carries: every picked note showing if it is picked; otherwise just it.</summary>
    public IReadOnlyList<NoteViewModel> Carried(NoteViewModel n) =>
        n.IsPicked ? Shown().Where(v => v.IsPicked).ToList() : [n];

    /// <summary>Move several notes to a column together (those with a ticket stay where their ticket puts them).</summary>
    public void Move(IEnumerable<string> noteIds, string column)
    {
        if (column.Equals(NoteStore.Ticketed, StringComparison.OrdinalIgnoreCase) || column == "Archive") return;
        var moved = false;
        foreach (var id in noteIds)
        {
            var n = _all.FirstOrDefault(x => x.Id == id);
            if (n is null || n.Ticket.Length > 0 || n.Column == column) continue;
            NoteStore.Save(Folder, n with { Column = column }, FileStore);
            moved = true;
        }
        if (moved) _ = Reload();
    }

    public void Move(string noteId, string column)
    {
        // Ticketed and the archive follow the ticket, not where a note is dropped
        if (column.Equals(NoteStore.Ticketed, StringComparison.OrdinalIgnoreCase) || column == "Archive") return;
        var n = _all.FirstOrDefault(x => x.Id == noteId);
        if (n is null || n.Ticket.Length > 0 || n.Column == column) return;
        NoteStore.Save(Folder, n with { Column = column }, FileStore);
        _ = Reload();
    }

    internal void Saved(string? message = null)
    {
        Editor = null;
        _notice = message;
        _ = Reload();
    }
}

public sealed record ColourChoice(string Name, IBrush Brush, IRelayCommand Command);

public sealed partial class NoteColumn(string name, IEnumerable<NoteViewModel> notes, bool isArchive = false) : ObservableObject
{
    public string Name { get; } = name;
    public bool IsArchive { get; } = isArchive;
    public ObservableCollection<NoteViewModel> Notes { get; } = new(notes);

    /// <summary>Set for the wall's own columns; Ticketed and the archive follow the tickets and can't be edited.</summary>
    public NotesViewModel? Wall { get; init; }
    public bool IsEditable => Wall is not null;
    public int All { get; init; }
    public bool CanShiftLeft { get; init; }
    public bool CanShiftRight { get; init; }
    public bool CanRemove { get; init; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHeaderPlain))] public partial bool IsRenaming { get; set; }
    [ObservableProperty] public partial string EditName { get; set; } = name;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHeaderPlain))] public partial bool ConfirmingRemove { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    public bool IsHeaderPlain => !IsRenaming && !ConfirmingRemove;
    public string RemoveQuestion => All == 0 ? $"Remove {Name}?" : $"Remove {Name}? Its {(All == 1 ? "note goes" : $"{All} notes go")} to the first column.";

    [RelayCommand] void StartRename() { if (Wall is null) return; EditName = Name; Error = ""; IsRenaming = true; Wall.Hold(this); }
    [RelayCommand] void CommitRename() => Wall?.RenameColumn(this, EditName);
    [RelayCommand] void CancelRename() { IsRenaming = false; Error = ""; Wall?.Release(); }
    [RelayCommand] void ShiftLeft() => Wall?.ShiftColumn(this, -1);
    [RelayCommand] void ShiftRight() => Wall?.ShiftColumn(this, 1);
    [RelayCommand] void AskRemove() { if (Wall is null || !CanRemove) return; Error = ""; ConfirmingRemove = true; Wall.Hold(this); }
    [RelayCommand] void Remove() => Wall?.RemoveColumn(this);
    [RelayCommand] void KeepIt() { ConfirmingRemove = false; Error = ""; Wall?.Release(); }
}

public sealed partial class NoteViewModel(Note note, NotesViewModel wall, string? ticketStatus = null) : ObservableObject
{
    [ObservableProperty] public partial bool IsPicked { get; set; }
    public bool IsArchived { get; init; }
    public double PaperOpacity => IsArchived ? 0.6 : 1;
    public Note Note { get; } = note;
    public string Id => Note.Id;
    public string Text => Note.Text;
    /// <summary>The note's picture, small (it sits on a polaroid), or null: a note with one is drawn as a polaroid.</summary>
    public Bitmap? Picture { get; } = NotesViewModel.LoadPicture(wall.Folder, note.Image, 400);
    public bool HasPicture => Picture is not null;
    /// <summary>What the paper is: the note's colour, shaded like paper, or a polaroid's card when it has a picture (the colour shows as its tape).</summary>
    public IBrush Paper => HasPicture ? NotesViewModel.PolaroidCard : NotesViewModel.PaperFor(note.Colour);
    public IBrush Tape => NotesViewModel.TapeFor(note.Colour);
    public IBrush Brush { get; } = NotesViewModel.BrushFor(note.Colour);
    public string Meta => string.Join(" ", Note.Tags.Select(t => "#" + t));
    /// <summary>"→ WOR-0015 · In Progress": the ticket and where it is on the board ("not found" once it's gone).</summary>
    public string Ticket => Note.Ticket.Length == 0 ? ""
        : $"→ {Note.Ticket} · " + (ticketStatus is null ? "not found" : ticketStatus.Length == 0 ? "Backlog" : ticketStatus);
    public bool HasTicket => Note.Ticket.Length > 0;
    public IRelayCommand GoToTicketCommand { get; } = new RelayCommand(() => wall.OpenTicket?.Invoke(note.Ticket));
    /// <summary>A small tilt, the same for a note every time it is drawn.</summary>
    public double Angle { get; } = TiltFor(note.Id);
    /// <summary>The tilt for a note id: -3 to 3 steps of 0.55. FNV-1a over the characters, because string.GetHashCode (and
    /// StringComparer.Ordinal's) is seeded per process, which made every note jump to a new angle at each start.</summary>
    public static double TiltFor(string id)
    {
        uint h = 2166136261;
        foreach (var c in id) h = (h ^ c) * 16777619;
        return ((int)(h % 7) - 3) * 0.55;
    }
    public void Edit() => wall.Edit(Note);
}

/// <summary>The side panel for a new or existing note.</summary>
public partial class NoteEditor : ObservableObject
{
    readonly NotesViewModel _wall;
    readonly Note? _note;
    public bool IsNew => _note is null;
    public string Heading => IsNew ? "New note" : "Note";
    public IReadOnlyList<string> ColumnNames => _wall.ColumnNames;
    [ObservableProperty] public partial string Text { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Brush))] public partial string Colour { get; set; }
    [ObservableProperty] public partial string TagsText { get; set; }
    [ObservableProperty] public partial string Column { get; set; }
    [ObservableProperty] public partial string Error { get; set; } = "";
    /// <summary>The note's picture as a name under the notes folder's images folder ("" for none).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Picture), nameof(HasPicture))] public partial string Image { get; set; } = "";
    public Bitmap? Picture => NotesViewModel.LoadPicture(_wall.Folder, Image, 600);
    public bool HasPicture => Picture is not null;
    public IBrush Brush => NotesViewModel.BrushFor(Colour);

    /// <summary>A picture was chosen: copy it into the wall's images folder and show it.</summary>
    public void SetPicture(string path)
    {
        try { Image = Pictures.Add(_wall.Folder, path, _wall.FileStore); Error = ""; }
        catch (Exception e) { Error = e.Message; }
    }

    [RelayCommand] void RemovePicture() => Image = "";
    public string Ticket => _note?.Ticket ?? "";
    public bool CanMakeTicket => _note is not null && _note.Ticket.Length == 0;
    public bool HasTicket => Ticket.Length > 0;

    [RelayCommand]
    void GoToTicket()
    {
        if (Ticket.Length == 0) return;
        _wall.Editor = null;
        _wall.OpenTicket?.Invoke(Ticket);
    }

    public NoteEditor(NotesViewModel wall, Note? note)
    {
        _wall = wall; _note = note;
        Text = note?.Text ?? "";
        Colour = note?.Colour ?? "yellow";
        TagsText = note is null ? "" : string.Join(", ", note.Tags);
        Column = note?.Column ?? wall.ColumnNames[0];
        Image = note?.Image ?? "";
        _typedSaved = Typed();
    }

    /// <summary>What's typed as it was last written to the note's file (when it opened, or by <see cref="SaveTyped"/>).</summary>
    string _typedSaved;

    string Typed() => string.Join("\u0001", Text, Colour, TagsText, Column, Image);

    /// <summary>Before a sync round (AUT-0004): write what's typed to the note's file if it changed since, leaving the paper
    /// open, so a pull never lands under unsaved text. Only a note already saved, on a wall under <paramref name="under"/>.</summary>
    public bool SaveTyped(string under)
    {
        if (_note is null || Text.Trim().Length == 0 || !AutoSync.Inside(_wall.Folder, under)) return false;
        var typed = Typed();
        if (typed == _typedSaved) return false;
        NoteStore.Save(_wall.Folder, Current(), _wall.FileStore);
        _typedSaved = typed;
        return true;
    }

    Note Current() => new(_note?.Id ?? NoteStore.NewId(), Text.Trim(), Column, Colour,
        TagsText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => t.TrimStart('#')).ToList(),
        _note?.Created ?? "", _note?.Ticket ?? "", Image);

    [RelayCommand]
    void Save()
    {
        if (Text.Trim().Length == 0) { Error = "A note needs some text."; return; }
        NoteStore.Save(_wall.Folder, Current(), _wall.FileStore);
        _wall.Saved();
    }

    [RelayCommand] void Cancel() => _wall.Saved();

    [RelayCommand]
    void Delete()
    {
        if (_note is not null) NoteStore.Delete(_wall.Folder, _note.Id, _wall.FileStore);
        _wall.Saved("Note moved to notes/.deleted");
    }

    [RelayCommand]
    async Task MakeTicket()
    {
        var board = _wall.TicketBoard?.Invoke();
        if (board is null) { Error = "This project has no board to put a ticket on."; return; }
        if (Text.Trim().Length == 0) { Error = "A note needs some text."; return; }
        try
        {
            var note = Current();
            var (_, card) = await _wall.CardMaking.Ticket(_wall.Folder, note, board, _wall.FileStore);
            _wall.Retitle(board, card, note.Text);
            _wall.Saved($"Made {card.Id}: {card.Title}");
        }
        catch (Exception e) { Error = e.Message; }
    }
}
