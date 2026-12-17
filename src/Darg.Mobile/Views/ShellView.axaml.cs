using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Darg.Mobile.ViewModels;

namespace Darg.Mobile.Views;

public partial class ShellView : UserControl
{
    public ShellView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        top.BackRequested += OnBackRequested;
        _pane = top.InputPane;
        if (_pane is not null)
        {
            _pane.StateChanged += OnInputPane;
            FitAbove(_pane.State == InputPaneState.Open ? _pane.OccludedRect : default);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top) top.BackRequested -= OnBackRequested;
        if (_pane is not null) _pane.StateChanged -= OnInputPane;
        _pane = null;
        base.OnDetachedFromVisualTree(e);
    }

    IInputPane? _pane;

    void OnInputPane(object? sender, InputPaneStateEventArgs e) =>
        FitAbove(e.NewState == InputPaneState.Open ? e.EndRect : default);

    public void FitAbove(Rect keyboard)
    {
        double lift = 0;
        if (keyboard.Height > 0 && TopLevel.GetTopLevel(this) is { } top
            && Body.TranslatePoint(new Point(0, Body.Bounds.Height + Body.Margin.Bottom), top) is { } bottom)
            lift = Math.Clamp(bottom.Y - keyboard.Top, 0, Body.Bounds.Height + Body.Margin.Bottom);
        Body.Margin = new Thickness(0, 0, 0, lift);
    }

    void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell && shell.Back()) e.Handled = true;
    }
}
