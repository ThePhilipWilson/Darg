using Avalonia.Controls;
using Darg.Mobile.ViewModels;

namespace Darg.Mobile.Views;

public partial class ReadPageView : UserControl
{
    public ReadPageView()
    {
        InitializeComponent();
        Body.LinkTapped += async target =>
        {
            if (DataContext is ReadPageViewModel page && page.Follow(target) is { } uri && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
                await launcher.LaunchUriAsync(uri);
        };
    }
}
