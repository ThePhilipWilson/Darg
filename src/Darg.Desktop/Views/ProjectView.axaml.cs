using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace Darg.Desktop.Views;

public partial class ProjectView : UserControl
{
    public ProjectView()
    {
        InitializeComponent();
        FitRail();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == Portrait.IsPortraitProperty) FitRail();
    }

    void FitRail()
    {
        bool portrait = Portrait.GetIsPortrait(this);
        var rail = this.FindControl<StackPanel>("Rail");
        var scroll = this.FindControl<ScrollViewer>("RailScroll");
        var plugins = this.FindControl<ItemsControl>("PluginRail");
        if (rail is null || scroll is null) return;
        rail.Orientation = portrait ? Orientation.Horizontal : Orientation.Vertical;
        rail.Margin = portrait ? new Thickness(8, 0) : new Thickness(0, 8, 0, 0);
        scroll.HorizontalScrollBarVisibility = portrait ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (plugins is not null)
            plugins.ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() =>
                new StackPanel { Orientation = portrait ? Orientation.Horizontal : Orientation.Vertical });
    }
}
