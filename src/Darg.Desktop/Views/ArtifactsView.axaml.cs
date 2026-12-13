using Avalonia.Controls;

namespace Darg.Desktop.Views;

public partial class ArtifactsView : UserControl
{
    public ArtifactsView()
    {
        InitializeComponent();
        // WOR-0480: tell the view model what area the web view fills, so the window can keep it clear of Fettle
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ViewModels.ArtifactsViewModel vm) vm.WebHost = this.FindControl<Control>("WebArea");
        };
    }
}
