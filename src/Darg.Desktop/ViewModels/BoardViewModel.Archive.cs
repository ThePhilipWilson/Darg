using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Archived boards (WOR-0265, <see cref="ArchivedBoards"/>): a board whose every card is done can be archived
/// from its tab's menu; it leaves the tabs (and so the All board, Move to board and Haiku's story placing) and is listed
/// under the header's Archived button, whose Restore brings it back as a tab.</summary>
public partial class BoardViewModel
{
    /// <summary>The root's: the archived boards' names, read as the section opens.</summary>
    HashSet<string>? _archivedNames;
    HashSet<string> ArchivedNames => Root._archivedNames ??= new(ArchivedBoards.Load(_project.Id, FileStore, instanceFolder: Services.InstanceFolder), StringComparer.OrdinalIgnoreCase);

    /// <summary>The archived boards that are still on disk, A to Z, for the Archived list.</summary>
    public ObservableCollection<ArchivedBoard> Archived { get; } = [];
    public bool HasArchived => Archived.Count > 0;
    public string ArchivedButtonText => $"Archived ({Archived.Count})";

    /// <summary>The boards on disk that aren't archived: the tabs.</summary>
    List<string> ShowingOnDisk() => ArchivedBoards.Showing(BoardStore.List(FileStore, _project.Boards), ArchivedNames);

    /// <summary>A copy of the archived names, for work off the UI thread (Haiku's story placing).</summary>
    List<string> ArchivedNow() => [.. ArchivedNames];

    /// <summary>The root's: the picked board is moving on because its board was archived, not picked, so the All board stays.</summary>
    bool _keepAll;

    /// <summary>The root's watcher on the archived-boards file, which lives in the project's .darg and so changes under a
    /// running Darg when a sync pulls another machine's archive or restore in (WOR-0288).</summary>
    IFileWatcher? _watchArchived;

    /// <summary>Watch the archived-boards file (its folder must exist; it does once the project has a .darg or boards).</summary>
    void WatchArchived()
    {
        try
        {
            var file = ArchivedBoards.FileFor(_project.Id, instanceFolder: Services.InstanceFolder);
            if (Path.GetDirectoryName(file) is not { } folder || !Directory.Exists(folder)) return;
            var t = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (s, _) => { ((DispatcherTimer)s!).Stop(); ArchivedChanged(); });
            _watchArchived?.Dispose();
            _watchArchived = _files.Watch(folder, Path.GetFileName(file));
            void Poke(FileChange e) => Ui.Post(() => { t.Stop(); t.Start(); });
            _watchArchived.Changed += Poke;
        }
        catch (Exception) { _watchArchived?.Dispose(); _watchArchived = null; } // no watching: an archive made elsewhere shows at the next start
    }

    /// <summary>The archived-boards file changed on disk: read it again and, when it differs from what shows (not Darg's
    /// own write), the tabs, rows and All board follow. A picked board archived elsewhere moves on as Archive board does.</summary>
    void ArchivedChanged()
    {
        if (_disposed || _parent is not null) return;
        var now = new HashSet<string>(ArchivedBoards.Load(_project.Id, FileStore, instanceFolder: Services.InstanceFolder), StringComparer.OrdinalIgnoreCase);
        if (_archivedNames is { } had && had.SetEquals(now)) return;
        _archivedNames = now;
        if (_also.RemoveWhere(now.Contains) > 0) ShownBoards.SaveLater(FileStore, _project.Id, _also.Order(StringComparer.OrdinalIgnoreCase), instanceFolder: Services.InstanceFolder);
        if (SelectedBoard is { } picked && now.Contains(picked) && Boards.FirstOrDefault(b => !now.Contains(b)) is { } next)
        {
            _keepAll = true;
            try { SelectedBoard = next; }
            finally { _keepAll = false; }
        }
        RefreshBoards();
        Apply();
    }

    /// <summary>A tab's Archive board: refused while any card on it isn't done (read from disk now, not the last pass), or
    /// when it is the only board left showing. Otherwise it goes from the tabs to the Archived list, kept for the project.</summary>
    public void ArchiveBoard(string board)
    {
        var root = Root;
        if (_project.Boards is null) return;
        string? why = null;
        try
        {
            var open = ArchivedBoards.OpenCards(BoardStore.Load(FileStore, Path.Combine(_project.Boards, board)));
            if (open > 0) why = $"{board} has {Cards(open)} not done yet; a board is archived once every card on it is done.";
        }
        catch (Exception e) { why = $"Couldn't read {board}: {e.Message}"; }
        if (why is null && root.Boards.Count(b => !b.Equals(board, StringComparison.OrdinalIgnoreCase)) == 0)
            why = $"{board} is the only board showing, so it stays.";
        if (why is not null) { root._notice = why; root.Apply(); return; }

        var names = root.ArchivedNames;
        names.Add(board);
        if (!ArchivedBoards.Save(_project.Id, names, FileStore, instanceFolder: Services.InstanceFolder)) { names.Remove(board); root._notice = $"Couldn't keep {board} as archived."; root.Apply(); return; }
        if (root._also.Remove(board)) ShownBoards.SaveLater(FileStore, _project.Id, root._also.Order(StringComparer.OrdinalIgnoreCase), instanceFolder: Services.InstanceFolder);
        // the picked board moves on first: RefreshBoards keeps the picked one listed whatever the folder says
        // (WOR-0288: on the All board, the pick moving on stays on the All board, which then leaves the archived one out)
        if (board.Equals(root.SelectedBoard, StringComparison.OrdinalIgnoreCase))
        {
            root._keepAll = true;
            try
            {
                root.SelectedBoard = root.Boards.FirstOrDefault(b => !b.Equals(board, StringComparison.OrdinalIgnoreCase) && root._also.Contains(b))
                                     ?? root.Boards.First(b => !b.Equals(board, StringComparison.OrdinalIgnoreCase));
            }
            finally { root._keepAll = false; }
        }
        root.RefreshBoards();
        root._notice = $"Archived {board}. The Archived button beside the tabs lists it; Restore brings it back.";
        root.Apply();
    }

    /// <summary>The Archived list's Restore: the board is a tab again, where it was in the kept order, and is picked.</summary>
    public void RestoreBoard(string board)
    {
        var root = Root;
        var names = root.ArchivedNames;
        if (!names.Remove(board)) return;
        if (!ArchivedBoards.Save(_project.Id, names, FileStore, instanceFolder: Services.InstanceFolder)) { names.Add(board); root._notice = $"Couldn't restore {board}."; root.Apply(); return; }
        root.RefreshBoards();
        if (root.Boards.Contains(board)) root.PickBoard(board, false);
        root._notice = $"Restored {board}.";
        root.Apply();
    }

    /// <summary>The Archived list and each tab's Archive item brought up to date from the last pass (no file read).</summary>
    void MarkArchive()
    {
        if (_parent is not null) return;
        var boards = _all?.Boards.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var t in Tabs) t.OpenCards = boards.TryGetValue(t.Name, out var b) ? ArchivedBoards.OpenCards(b) : -1;
        // the boards the last pass read, so a board deleted from disk leaves the list too
        var want = boards.Keys.Where(ArchivedNames.Contains).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var had = Archived.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        ListSync.Sync(Archived, want.Select(n => had.GetValueOrDefault(n) ?? new ArchivedBoard(this, n)).ToList());
        foreach (var a in Archived)
        {
            var b = boards[a.Name];
            a.OpenCards = ArchivedBoards.OpenCards(b);
            a.CardCount = b.AllCards.Count();
        }
        OnPropertyChanged(nameof(HasArchived));
        OnPropertyChanged(nameof(ArchivedButtonText));
    }

    static string Cards(int n) => n == 1 ? "1 card" : $"{n} cards";
}

/// <summary>A board in the Archived list: its name, how many cards it holds, and Restore.</summary>
public sealed partial class ArchivedBoard(BoardViewModel board, string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Detail))] public partial int CardCount { get; set; }
    /// <summary>Cards not done that have arrived since it was archived (an agent or a move put one there): it says so.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Detail), nameof(HasOpen))] public partial int OpenCards { get; set; }
    public bool HasOpen => OpenCards > 0;
    public string Detail => (CardCount == 1 ? "1 card" : $"{CardCount} cards") + (OpenCards > 0 ? $", {OpenCards} not done" : "");
    [RelayCommand] void Restore() => board.RestoreBoard(Name);
}
