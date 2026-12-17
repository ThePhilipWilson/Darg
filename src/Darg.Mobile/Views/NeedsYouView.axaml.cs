using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Darg.Mobile.ViewModels;

namespace Darg.Mobile.Views;

public partial class NeedsYouView : UserControl
{
    public static TimeSpan Every { get; set; } = TimeSpan.FromSeconds(5);

    readonly DispatcherTimer _timer;

    public NeedsYouView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = Every };
        _timer.Tick += (_, _) => (DataContext as NeedsYouViewModel)?.Poll();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Interval = Every;
        _timer.Start();
        (DataContext as NeedsYouViewModel)?.Poll();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
