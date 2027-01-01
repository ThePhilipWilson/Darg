using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MistakesViewModel : ObservableObject, IDisposable
{
    public string File { get; }
    readonly string _projectName;
    readonly IFileWatcher? _watch;
    readonly IUiTimer _debounce;
    List<Mistake> _all = [];

    public ObservableCollection<MistakeCategory> Tally { get; } = [];
    public ObservableCollection<MistakeCategory> ClassTally { get; } = [];
    public ObservableCollection<MistakeEntry> Entries { get; } = [];
    [ObservableProperty] public partial MistakeCategory? SelectedCategory { get; set; }
    [ObservableProperty] public partial MistakeCategory? SelectedClass { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool HasEntries { get; set; }

    readonly IShellOpen _shell;
    readonly IFileStore _fileStore;

    readonly IUiThread _ui;

    public Func<IReadOnlyList<BoardCard>>? CardsNow { get; set; }
    public Func<GateCard, Task>? MakeGateCard { get; set; }
    Task _gatePass = Task.CompletedTask;

    public MistakesViewModel(string file, string projectName, IShellOpen shell, IFileStore fileStore, IFileWatch? watch = null, IUiThread? ui = null, IUiTimers? timers = null)
    {

        _ui = ui ?? UiThreads.Real;

        _shell = shell;
        _fileStore = fileStore;
        File = file;
        _projectName = projectName;
        _debounce = (timers ?? UiTimers.Real).Create(TimeSpan.FromMilliseconds(300), () => { _debounce!.Stop(); Reload(); });
        try
        {
            var dir = Path.GetDirectoryName(file)!;
            _fileStore.CreateDirectory(dir);
            _watch = (watch ?? DiskFileWatch.Instance).Watch(dir, MistakeLog.FileName);
            void Poke(FileChange e) { StallWatch.Shared.Count("Watch.Mistakes"); _ui.Post(() => { _debounce.Stop(); _debounce.Start(); }); }
            _watch.Changed += Poke;
        }
        catch (Exception e) { Status = $"Can't watch {file}: {e.Message}"; }
        Reload();
    }

    public void Reload()
    {
        using var timing = StallWatch.Shared.Section("Mistakes.Reload");
        _all = MistakeLog.Read(File, _fileStore);
        var keep = SelectedCategory?.Name;
        var keepClass = SelectedClass?.Name;
        Tally.Clear();
        Tally.Add(new MistakeCategory(null, _all.Count));
        foreach (var (name, count) in MistakeLog.Tally(_all)) Tally.Add(new MistakeCategory(name, count, known: MistakeLog.IsKnown(name)));
        ClassTally.Clear();
        ClassTally.Add(new MistakeCategory(null, _all.Count));
        foreach (var (name, count) in MistakeLog.TallyClasses(_all)) ClassTally.Add(new MistakeCategory(name, count));
        _selecting = true;
        SelectedCategory = Tally.FirstOrDefault(t => t.Name == keep) ?? Tally[0];
        SelectedClass = ClassTally.FirstOrDefault(t => t.Name == keepClass) ?? ClassTally[0];
        _selecting = false;
        Apply();
        var due = Tally.Concat(ClassTally).Where(t => t.Due).Select(t => t.Name).ToList();
        var unknown = Tally.Where(t => t.Unknown).Select(t => t.Name).ToList();
        Status = !_fileStore.Exists(File) ? $"No mistakes logged yet. Agents write them to {File}."
            : $"{_all.Count} {(_all.Count == 1 ? "entry" : "entries")} in {File}"
              + (due.Count > 0 ? $" · {string.Join(", ", due)} {(due.Count == 1 ? "has" : "have")} come up {MistakeLog.GateAt}+ times: a card to draft the gate is made" : "")
              + (unknown.Count > 0 ? $" · not in the category list: {string.Join(", ", unknown)}" : "");
        _ = CheckGate();
    }
    public Task CheckGate()
    {
        if (CardsNow is not { } cardsNow || MakeGateCard is not { } make) return Task.CompletedTask;
        var entries = _all;
        if (entries.Count < MistakeLog.GateAt) return Task.CompletedTask;
        async Task Pass()
        {
            try
            {
                var due = await Task.Run(() => MistakeGate.Due(entries, cardsNow()));
                foreach (var card in due) await make(card);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _ui.Post(() => Status = $"Couldn't make a gate card: {e.Message}"); }
        }
        return _gatePass = _gatePass.ContinueWith(_ => Pass(), TaskScheduler.Default).Unwrap();
    }
    bool _selecting;
    partial void OnSelectedCategoryChanged(MistakeCategory? value) { if (!_selecting) Apply(); }
    partial void OnSelectedClassChanged(MistakeCategory? value) { if (!_selecting) Apply(); }

    void Apply()
    {
        var pick = SelectedCategory?.Name;
        var pickClass = SelectedClass?.Name;
        var shown = _all.Select((m, i) => (m, i))
            .Where(x => pick is null || x.m.Categories.Contains(pick))
            .Where(x => pickClass is null || x.m.Class == pickClass)
            .OrderByDescending(x => x.m.Date ?? DateOnly.MinValue).ThenByDescending(x => x.i)
            .Select(x => new MistakeEntry(x.m));
        Entries.Clear();
        foreach (var e in shown) Entries.Add(e);
        HasEntries = _all.Count > 0;
    }

    [RelayCommand]
    void OpenFile()
    {
        try
        {
            MistakeLog.Ensure(File, _projectName, _fileStore);
            if (!_shell.Open(File)) Status = $"Can't open {File}";
        }
        catch (Exception e) { Status = $"Can't open {File}: {e.Message}"; }
    }

    public void Dispose()
    {
        _watch?.Dispose();
        _debounce.Stop();
    }
}

/// <summary>One row of the category or class tally. A category the fixed list does not name is Unknown: shown as such, never gated.</summary>
public sealed class MistakeCategory(string? name, int count, bool known = true)
{
    public string? Name { get; } = name;
    public int Count { get; } = count;
    public bool Unknown { get; } = name is not null && !known;
    public string Label => Name is null ? "All" : Unknown ? $"{Name} (unknown)" : Name;
    public bool Due => Name is not null && !Unknown && Count >= MistakeLog.GateAt;
    public string Tip => Name is null ? "Every entry in the log"
        : Unknown ? $"{Count} {(Count == 1 ? "entry" : "entries")} use a category that is not in the log's category list, so it is not counted as one"
        : Due ? $"{Count} times: a rule written down hasn't held, so this wants a hook or gate" : $"{Count} {(Count == 1 ? "entry" : "entries")}";
}

public sealed class MistakeEntry(Mistake m)
{
    public string Title { get; } = m.Title;
    public string Meta { get; } = string.Join(" · ", new[]
    {
        m.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
        m.CaughtBy.Length > 0 ? $"caught by {m.CaughtBy}" : "",
        string.Join(", ", m.Categories.Select(c => MistakeLog.IsKnown(c) ? c : $"{c} (unknown)")),
        m.Class.Length > 0 ? $"class {m.Class}" : "",
    }.Where(s => s.Length > 0));
    public string Body { get; } = m.Body;
}
