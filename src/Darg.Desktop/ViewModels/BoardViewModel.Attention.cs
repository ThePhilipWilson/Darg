using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class BoardViewModel
{
    NewInAttention? _fresh;
    NewInAttention Fresh => Root._fresh ??= NewInAttention.Load(_project.Id, FileStore, instanceFolder: Services.InstanceFolder);

    public Func<bool>? OnScreen { get => _parent is null ? field : _parent.OnScreen; set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNewAttention), nameof(NewAttentionTip))] public partial int NewAttention { get; set; }
    public bool HasNewAttention => NewAttention > 0;
    public string NewAttentionTip => NewAttention == 1 ? "1 card new in For Human Attention" : $"{NewAttention} cards new in For Human Attention";

    void AttentionLanded(ProjectBoards all)
    {
        Fresh.Read(all.Boards);
        SeeAttention();
    }

    public void SeeAttention()
    {
        var root = Root;
        if (root.OnScreen?.Invoke() == true)
        {
            var showing = root.ShowingAll ? root.Boards.ToList() : root.Rows.Select(r => r.SelectedBoard).OfType<string>().ToList();
            foreach (var b in showing) Fresh.Seen(b);
        }
        root.MarkFresh();
    }

    void SeeCard(string cardId)
    {
        if (Fresh.SeenCard(cardId)) Root.MarkFresh();
    }

    void MarkFresh()
    {
        var fresh = Fresh;
        foreach (var tab in Tabs) tab.NewCount = fresh.On(tab.Name).Count;
        NewAttention = fresh.Count;
    }
}
