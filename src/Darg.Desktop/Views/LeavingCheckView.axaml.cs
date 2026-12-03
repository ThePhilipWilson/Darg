using Avalonia.Controls;
using Avalonia.Input;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class LeavingCheckView : UserControl
{
    public LeavingCheckView() => InitializeComponent();

    /// <summary>A click on the dimmed page behind the panel closes it, as Close does.</summary>
    void BackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is LeavingCheckViewModel vm) vm.CloseCommand.Execute(null);
    }
}
