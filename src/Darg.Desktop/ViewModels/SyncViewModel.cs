using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The Sync section (AUT-0006 opens it from the footer's line; the plan's Question puts it on the rail only while
/// the project has a conflict): where the project's sync stands and the conflicts kept in its <c>.darg</c>, each with both
/// versions kept. Showing both side by side and settling them is AUT-0007's.</summary>
public partial class SyncViewModel(ProjectViewModel project) : ObservableObject
{
    public string Folder { get; } = ProjectData.Root(project.Config.Id);

    public ObservableCollection<SyncConflictRow> Conflicts { get; } = [];

    /// <summary>The state in a line: the footer's words, and when.</summary>
    [ObservableProperty] public partial string State { get; set; } = "";

    /// <summary>What there is to say about the conflicts, or why there are none to show.</summary>
    [ObservableProperty] public partial string Status { get; set; } = "";

    int _reading;

    /// <summary>Read the conflicts again (off the UI thread) and say the state as the footer does.</summary>
    public void Reload()
    {
        var now = DateTimeOffset.Now;
        State = project.LastSync is { } s
            ? $"{SyncLineViewModel.Words(s, false, now)} · last round ended {s.When.LocalDateTime:HH:mm}" + (s.Reason.Length > 0 && s.Kind != SyncKind.Synced ? $" · {s.Reason}" : "")
            : project.SyncRunning ? "syncing…"
            : ProjectData.IsSynced(Folder) ? "No round has ended on this machine since Darg opened." : "This project's .darg isn't on its darg branch yet: Sync now in the footer puts it there.";
        var at = ++_reading;
        var folder = Folder;
        Task.Run(() => SyncConflicts.List(folder)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (at != _reading) return;
            var here = Machines.This();
            var rows = t.IsCompletedSuccessfully ? t.Result.Select(c => SyncConflictRow.From(c, here)).ToList() : [];
            Conflicts.Clear();
            foreach (var r in rows) Conflicts.Add(r);
            Status = t.IsCompletedSuccessfully
                ? rows.Count switch
                {
                    0 => "No conflicts.",
                    1 => "1 file both machines changed. Both versions are kept: the other machine's in the file, this machine's beside it.",
                    var n => $"{n} files both machines changed. Both versions of each are kept: the other machine's in the file, this machine's beside it.",
                }
                : $"Couldn't read {SyncConflicts.FileIn(folder)}: {t.Exception?.GetBaseException().Message}";
        }), TaskScheduler.Default);
    }
}

/// <summary>A conflict as the Sync section lists it: the file, what happened, when, and where each version is.</summary>
public sealed record SyncConflictRow(string Path, string What, string When, string Where)
{
    public static SyncConflictRow From(SyncConflict c, MachineMark here)
    {
        string Who(MachineMark? m) => m is null ? "another machine" : Machines.Label(m, here);
        var what = c.Kind switch
        {
            ConflictKind.MineDeleted => $"{Who(c.Mine)} deleted it, {Who(c.Theirs)} changed it",
            ConflictKind.TheirsDeleted => $"{Who(c.Theirs)} deleted it, {Who(c.Mine)} changed it",
            _ => $"changed on {Who(c.Theirs)} and {Who(c.Mine)}",
        };
        var where = c.Kind switch
        {
            ConflictKind.Edited => $"{Who(c.Theirs)}'s version is in the file, {Who(c.Mine)}'s in {string.Join(", ", c.MineFiles)}",
            ConflictKind.MineDeleted => $"{Who(c.Theirs)}'s changed version is in the file",
            _ => $"{Who(c.Mine)}'s changed version is in the file",
        };
        return new SyncConflictRow(c.Path, what, c.When.LocalDateTime.ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture), where);
    }
}
