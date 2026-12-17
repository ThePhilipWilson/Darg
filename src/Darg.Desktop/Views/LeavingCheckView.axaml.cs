using Avalonia.Controls;
using Avalonia.Input;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class LeavingCheckView : UserControl
{
    public LeavingCheckView() => InitializeComponent();

    void BackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is LeavingCheckViewModel vm) vm.CloseCommand.Execute(null);
    }
}
