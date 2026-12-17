using Avalonia.Controls;

namespace Darg.Desktop.Views;

public partial class ArtifactsView : UserControl
{
    public ArtifactsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ViewModels.ArtifactsViewModel vm) vm.WebHost = this.FindControl<Control>("WebArea");
        };
    }
}
