using Avalonia;
using Avalonia.Controls;

namespace Darg.Desktop.Views;

public sealed class GoToBottom : Button
{
    public const string Plain = "↓ Newest";
    public const string Waiting = "↓ Waiting on you: answer below";

    public static readonly StyledProperty<bool> NeedsProperty = AvaloniaProperty.Register<GoToBottom, bool>(nameof(Needs));

    public bool Needs { get => GetValue(NeedsProperty); set => SetValue(NeedsProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    public GoToBottom()
    {
        Classes.Add("gotobottom");
        Content = Plain;
        IsVisible = false;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        Avalonia.Automation.AutomationProperties.SetName(this, "Go to newest");
        ToolTip.SetTip(this, "Scroll to the newest messages and keep following them");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NeedsProperty)
        {
            PseudoClasses.Set(":needs", Needs);
            Content = Needs ? Waiting : Plain;
        }
    }
}
