using Avalonia;
using Avalonia.Controls;

namespace Darg.Desktop.Views;

/// <summary>The "go to the newest" button floating over a transcript (WOR-0252): shown by
/// <see cref="StickToBottom"/> while the person has scrolled up away from the end, and a click takes them
/// back there, following again. <see cref="Needs"/> (bound to the agent waiting on the person) makes it the
/// accent colour and says so, since the agent's question or permission ask is then at the end, out of view.
/// Styled as <c>Button.gotobottom</c> (<c>:needs</c>) in App.axaml.</summary>
public sealed class GoToBottom : Button
{
    public const string Plain = "↓ Newest";
    public const string Waiting = "↓ Waiting on you: answer below";

    public static readonly StyledProperty<bool> NeedsProperty = AvaloniaProperty.Register<GoToBottom, bool>(nameof(Needs));

    /// <summary>The agent is waiting on the person (a question or permission ask at the end).</summary>
    public bool Needs { get => GetValue(NeedsProperty); set => SetValue(NeedsProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    public GoToBottom()
    {
        Classes.Add("gotobottom");
        Content = Plain;
        IsVisible = false;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center; // the corner is Fettle's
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
