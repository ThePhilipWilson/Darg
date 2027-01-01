namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    bool _portrait;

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

    public bool IsPortrait => Root._portrait;

    void PortraitChanged()
    {
        OnPropertyChanged(nameof(IsPortrait));
        foreach (var l in Lists) l.PortraitChanged();
    }
}
