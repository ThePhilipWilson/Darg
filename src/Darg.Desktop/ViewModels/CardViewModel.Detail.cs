using CommunityToolkit.Mvvm.ComponentModel;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public sealed partial class CardViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompact), nameof(IsFull), nameof(ShowsExtras), nameof(ShowImproveHere), nameof(ShowsKindHere),
        nameof(HasPriorityHere), nameof(ShowsBoardHere), nameof(WorkOnText), nameof(RunQaText), nameof(TitleLines), nameof(ShowsExcerpt),
        nameof(ShowsAge))]
    public partial TileDetail Detail { get; set; } = TileDetail.Normal;

    public bool IsCompact => Detail == TileDetail.Compact;
    public bool IsFull => Detail == TileDetail.Full;
    public bool ShowsExtras => !IsCompact;
    public bool ShowImproveHere => ShowImprove && !IsCompact;
    public bool ShowsKindHere => ShowsKind && !IsCompact;
    public bool HasPriorityHere => HasPriority && !IsCompact;
    public bool ShowsBoardHere => ShowsBoard && !IsCompact;
    partial void OnShowsBoardChanged(bool value) => OnPropertyChanged(nameof(ShowsBoardHere));
    public string WorkOnText => IsCompact ? "▶" : "▶ Work on";
    public string RunQaText => IsCompact ? "🧪" : "🧪 Run QA";
    public int TitleLines => IsCompact ? 3 : 0;

    public string Excerpt => field ??= TileText.Excerpt(Card.Description);
    public bool ShowsExcerpt => IsFull && Excerpt.Length > 0;
    public TimeProvider Clock { get; set; } = TimeProvider.System;
    public string Age => TileText.InColumn(Card.InColumnSince, Clock.GetLocalNow().DateTime);
    public bool ShowsAge => IsFull && Age.Length > 0;
}
