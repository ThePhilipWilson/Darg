using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>Cards new in For Human Attention (WOR-0264, <see cref="NewInAttention"/>): each board tab with any carries
/// their count, the All tab the project's, and the project's tab and the rail's Board button too
/// (<see cref="NewAttention"/>). They stop being new once their board is on screen (the project's Board section showing
/// it, in a window the person is at), their panel is opened, or they leave the column.</summary>
public partial class BoardViewModel
{
    /// <summary>The root's: what is new, kept per project.</summary>
    NewInAttention? _fresh;
    NewInAttention Fresh => Root._fresh ??= NewInAttention.Load(_project.Id, FileStore, instanceFolder: Services.InstanceFolder);

    /// <summary>Set by the project: whether the Board section is on screen, in the project showing, in a window the person
    /// is at. Only then does a board showing count as seen.</summary>
    public Func<bool>? OnScreen { get => _parent is null ? field : _parent.OnScreen; set; }

    /// <summary>How many cards are new in the project's attention columns (the All tab, the project's tab, the rail).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNewAttention), nameof(NewAttentionTip))] public partial int NewAttention { get; set; }
    public bool HasNewAttention => NewAttention > 0;
    public string NewAttentionTip => NewAttention == 1 ? "1 card new in For Human Attention" : $"{NewAttention} cards new in For Human Attention";

    /// <summary>A pass read every board: arrivals in an attention column are new, then whatever is on screen is seen.</summary>
    void AttentionLanded(ProjectBoards all)
    {
        Fresh.Read(all.Boards);
        SeeAttention();
    }

    /// <summary>The boards showing are seen, if the section is on screen, and the tabs marked. Called as a pass lands, the
    /// boards showing change, and the project, section or window comes back to the person.</summary>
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

    /// <summary>A card's panel opened: the card is seen.</summary>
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
