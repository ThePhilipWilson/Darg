using CommunityToolkit.Mvvm.ComponentModel;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    bool _portrait;
    string? _currentListId;

    public bool Portrait
    {
        get => Root._portrait;
        set
        {
            var root = Root;
            if (root._portrait == value) return;
            root._portrait = value;
            foreach (var row in root.Rows.Concat(root._allRows).Append(root).Distinct()) row.PortraitChanged();
        }
    }

    public bool ShowsListStrip => Portrait && Lists.Count > 1;

    public ListViewModel? CurrentList =>
        Lists.FirstOrDefault(l => l.Id == _currentListId && l.IsOpen) ?? Lists.FirstOrDefault(l => l.IsOpen) ?? Lists.FirstOrDefault();

    public void SelectList(ListViewModel list)
    {
        if (list.IsMinimized) list.ToggleMinimizedCommand.Execute(null);
        _currentListId = list.Id;
        CurrentListChanged();
    }

    public void StepList(int by)
    {
        var open = Lists.Where(l => l.IsOpen).ToList();
        var at = open.IndexOf(CurrentList!);
        if (at < 0 || open.Count == 0) return;
        var to = Math.Clamp(at + by, 0, open.Count - 1);
        if (to != at) SelectList(open[to]);
    }

    void PortraitChanged()
    {
        OnPropertyChanged(nameof(ShowsListStrip));
        CurrentListChanged();
    }

    internal void CurrentListChanged()
    {
        OnPropertyChanged(nameof(CurrentList));
        OnPropertyChanged(nameof(ShowsListStrip));
        foreach (var l in Lists) l.CurrentChanged();
    }
}
