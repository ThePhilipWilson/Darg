using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class SyncViewModel(ProjectViewModel project) : ObservableObject
{
    public string Folder { get; } = ProjectData.Root(project.Config.Id, project.Services.InstanceFolder);

    public ObservableCollection<SyncConflictRow> Conflicts { get; } = [];

    public ObservableCollection<SyncHistoryRow> History { get; } = [];

    [ObservableProperty] public partial string State { get; set; } = "";

    [ObservableProperty] public partial string Status { get; set; } = "";

    [ObservableProperty] public partial string HistoryStatus { get; set; } = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOpen), nameof(ShowsVersions))]
    public partial SyncConflictRow? Opened { get; set; }

    public bool HasOpen => Opened is not null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsVersions))]
    public partial bool Editing { get; set; }

    public bool ShowsVersions => Opened is not null && !Editing;

    [ObservableProperty] public partial string EditText { get; set; } = "";

    [ObservableProperty] public partial string Said { get; set; } = "";

    public string OnOff => project.Config.Syncs
        ? "Sync is on for this project: it syncs at open, on focus, every 5 minutes and after changes."
        : "Sync is off for this project: Setup's Sync .darg tick turns it on.";

    public Action? RoundNow { get; set; }

    public Func<Task>? SyncNowAsked { get; set; }

    int _reading;

    (DateTimeOffset At, string Label)? _settled;

    public void Reload()
    {
        var now = project.Services.Clock.GetLocalNow();
        OnPropertyChanged(nameof(OnOff));
        State = project.LastSync is { } s
            ? $"{SyncLineViewModel.Words(s, false, now)} · last round ended {s.When.LocalDateTime:HH:mm}" + (s.Reason.Length > 0 && s.Kind != SyncKind.Synced ? $" · {s.Reason}" : "")
            : project.SyncRunning ? "syncing…"
            : DiskProjectData.IsSynced(Folder) ? "No round has ended on this machine since Darg opened." : "This project's .darg isn't on its darg branch yet: Sync now puts it there.";
        if (_settled is { } done && project.LastSync is { } last && last.When > done.At && !project.SyncRunning)
        {
            Said = done.Label + (last.Kind == SyncKind.Synced
                ? " Pushed: the other machine takes it at its next sync."
                : $" The round after it: {SyncLineViewModel.Words(last, false, now)}.");
            _settled = null;
        }
        var at = ++_reading;
        var folder = Folder;
        var id = project.Config.Id;
        var here = project.Services.Machine;
        var files = project.Files;
        Task.Run(() => (Conflicts: SyncConflicts.List(folder).Select(c => SyncConflictRow.Read(files, folder, c, here)).ToList(), History: SyncHistory.Read(files, id, project.Services.InstanceFolder)))
            .ContinueWith(t => project.Ui.Post(() =>
            {
                if (at != _reading) return;
                var rows = t.IsCompletedSuccessfully ? t.Result.Conflicts : [];
                var opened = Opened?.Path;
                Conflicts.Clear();
                foreach (var r in rows) Conflicts.Add(r);
                Status = t.IsCompletedSuccessfully
                    ? rows.Count switch
                    {
                        0 => "No conflicts.",
                        1 => "1 file both machines changed. Both versions are kept; open it to see them side by side and keep one.",
                        var n => $"{n} files both machines changed. Both versions of each are kept; open one to see them side by side and keep one.",
                    }
                    : $"Couldn't read {SyncConflicts.FileIn(folder)}: {t.Exception?.GetBaseException().Message}";
                var again = rows.FirstOrDefault(r => string.Equals(r.Path, opened, StringComparison.OrdinalIgnoreCase));
                if (again is null) { Opened = null; Editing = false; }
                else if (!Editing) Opened = again;

                History.Clear();
                foreach (var h in t.IsCompletedSuccessfully ? t.Result.History : []) History.Add(new SyncHistoryRow(h, project.Services.Clock));
                HistoryStatus = History.Count == 0 ? "No syncs on this machine yet." : History.Count == 1 ? "The last sync on this machine." : $"The last {History.Count} syncs on this machine, newest first.";
            }), TaskScheduler.Default);
    }

    [RelayCommand]
    void Open(SyncConflictRow? row)
    {
        Editing = false;
        Said = "";
        Opened = row;
    }

    [RelayCommand]
    void Close()
    {
        Editing = false;
        Opened = null;
    }

    [RelayCommand]
    void KeepLeft() => Settle(SyncKeep.Theirs);

    [RelayCommand]
    void KeepRight() => Settle(SyncKeep.Mine);

    [RelayCommand]
    void Edit()
    {
        if (Opened is not { } o) return;
        EditText = o.Left ?? o.Right ?? "";
        Said = "";
        Editing = true;
    }

    [RelayCommand]
    void CancelEdit() => Editing = false;

    [RelayCommand]
    void Done() => Settle(SyncKeep.Done, EditText);

    [RelayCommand]
    async Task SyncNow()
    {
        if (SyncNowAsked is { } go) await go();
    }

    void Settle(SyncKeep keep, string? text = null)
    {
        if (Opened is not { } o) return;
        var folder = Folder;
        var label = keep switch
        {
            SyncKeep.Theirs => $"Kept {o.LeftWho}'s version of {o.Thing}.",
            SyncKeep.Mine => $"Kept {o.RightWho}'s version of {o.Thing}.",
            _ => $"Kept the merged version of {o.Thing}.",
        };
        try
        {
            if (text is not null)
            {
                var file = Path.Combine(folder, o.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
            }
            if (!SyncConflicts.Settle(folder, o.Path, keep)) label = $"{o.Thing} was settled already.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Said = $"Couldn't settle {o.Thing}: {e.Message}";
            return;
        }
        Said = label + " Syncing it to the other machine…";
        _settled = (project.Services.Clock.GetLocalNow(), label);
        Editing = false;
        Opened = null;
        Reload();
        RoundNow?.Invoke();
    }
}

public sealed record SyncConflictRow(string Path, string Thing, string What, string When, string Where,
    string LeftWho, string RightWho, string? Left, string? Right, IReadOnlyList<SyncDiffLine> Lines)
{
    public string KeepLeftText => $"Keep {LeftWho}'s";
    public string KeepRightText => $"Keep {RightWho}'s";
    public string LeftHead => Left is null ? $"{Cap(LeftWho)}'s: deleted" : $"{Cap(LeftWho)}'s version (in the file)";
    public string RightHead => Right is null ? $"{Cap(RightWho)}'s: deleted" : $"{Cap(RightWho)}'s version" + (Left is not null ? " (beside it)" : " (in the file)");
    public string OtherText => Left is null ? "" : Right ?? "";
    public string OtherHead => Left is null || Right is null ? "The other version: deleted" : $"{Cap(RightWho)}'s version, for reference";
    public string EditHead => $"{Path}: edit to the version to keep, then Done";
    public int Differing => Lines.Count(l => l.Marked);

    static string Cap(string s) => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    public static SyncConflictRow Read(IFileStore files, string root, SyncConflict c, MachineMark here)
    {
        string Who(MachineMark? m) => m is null ? "another machine" : Machines.Label(m, here);
        var (theirs, mine) = SyncConflicts.Versions(root, c);
        var (left, right) = (Who(c.Theirs), Who(c.Mine));
        if (left == right) (left, right) = ($"{left} (pulled)", $"{right} (here)");
        var what = c.Kind switch
        {
            ConflictKind.MineDeleted => $"{Cap(right)} deleted it, {left} changed it",
            ConflictKind.TheirsDeleted => $"{Cap(left)} deleted it, {right} changed it",
            _ => $"Changed on {left} and {right}",
        };
        var where = c.Kind switch
        {
            ConflictKind.Edited => $"{Cap(left)}'s version is in the file, {right}'s beside it in {string.Join(", ", c.MineFiles)}",
            ConflictKind.MineDeleted => $"{Cap(left)}'s changed version is in the file",
            _ => $"{Cap(right)}'s changed version is in the file",
        };
        var lines = LineDiff.Rows(theirs, mine).Select(SyncDiffLine.From).ToList();
        return new SyncConflictRow(c.Path, SyncConflicts.Describe(files, root, c), what,
            c.When.LocalDateTime.ToString("d MMM HH:mm", CultureInfo.InvariantCulture), where, left, right, theirs, mine, lines);
    }
}

public sealed record SyncDiffLine(string Left, string Right, bool Marked, bool LeftBlank, bool RightBlank)
{
    public static SyncDiffLine From(DiffRow r) =>
        new(r.Left ?? "", r.Right ?? "", r.Kind != DiffKind.Same, r.Left is null, r.Right is null);
}

public sealed record SyncHistoryRow(SyncHistoryEntry Entry, TimeProvider Clock)
{
    public string When => Entry.When.LocalDateTime.Date == Clock.GetLocalNow().Date
        ? Entry.When.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)
        : Entry.When.LocalDateTime.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
    public string Line => Entry.Line;
    public bool Failed => Entry.Failed;
    public bool Conflicted => Entry.Kind == SyncKind.Conflict;
}
