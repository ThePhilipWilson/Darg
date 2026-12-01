using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>WOR-0257: how much the card's tile shows, set by the tile from its own width (<see cref="Views.TileFit"/>),
/// so a column dragged narrow drops the extras and one dragged wide shows the description's first lines. A card shows
/// in one tile at a time (its list's, or its queue's lane), so the tile's width is the card's.</summary>
public sealed partial class CardViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompact), nameof(IsFull), nameof(ShowsExtras), nameof(ShowImproveHere), nameof(ShowsKindHere),
        nameof(HasPriorityHere), nameof(ShowsBoardHere), nameof(WorkOnText), nameof(RunQaText), nameof(TitleLines), nameof(ShowsExcerpt),
        nameof(ShowsAge))]
    public partial TileDetail Detail { get; set; } = TileDetail.Normal;

    public bool IsCompact => Detail == TileDetail.Compact;
    public bool IsFull => Detail == TileDetail.Full;
    /// <summary>Labels, queue chips and the working agent's activity: left off a compact tile.</summary>
    public bool ShowsExtras => !IsCompact;
    public bool ShowImproveHere => ShowImprove && !IsCompact;
    public bool ShowsKindHere => ShowsKind && !IsCompact;
    public bool HasPriorityHere => HasPriority && !IsCompact;
    public bool ShowsBoardHere => ShowsBoard && !IsCompact;
    partial void OnShowsBoardChanged(bool value) => OnPropertyChanged(nameof(ShowsBoardHere));
    /// <summary>A compact tile's buttons are their icons alone (their tooltips say what they do).</summary>
    public string WorkOnText => IsCompact ? "▶" : "▶ Work on";
    public string RunQaText => IsCompact ? "🧪" : "🧪 Run QA";
    /// <summary>A compact tile's title stops at three lines; otherwise it wraps whole.</summary>
    public int TitleLines => IsCompact ? 3 : 0;

    public string Excerpt => field ??= TileText.Excerpt(Card.Description);
    public bool ShowsExcerpt => IsFull && Excerpt.Length > 0;
    public string Age => TileText.InColumn(Card.InColumnSince, DateTime.Now);
    public bool ShowsAge => IsFull && Age.Length > 0;
}
