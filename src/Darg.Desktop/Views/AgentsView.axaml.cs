using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class AgentsView : UserControl
{
    readonly StickToBottom _follow;
    readonly UserJumps _jumps;
    AgentsViewModel? _vm;

    /// <summary>Search within the agent's chat (WOR-0311).</summary>
    public TranscriptFind Find { get; }

    public AgentsView()
    {
        InitializeComponent();
        _follow = new StickToBottom(Scroll, ToBottom);
        Find = new TranscriptFind(Transcript, _follow);
        MiddleScroll.On(Scroll); // WOR-0310: middle-click autoscroll through a long chat
        _jumps = new UserJumps(Scroll, Transcript, PrevUser, NextUser, UserJumpBar);
        // Alt+Up / Alt+Down jump between the person's messages (WOR-0309); bubbling, so a ComboBox's own Alt+Down
        // (open its list) is left to it
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Alt || _vm?.Shown is null) return;
            if (e.Key == Key.Up) { _jumps.Previous(); e.Handled = true; }
            else if (e.Key == Key.Down) { _jumps.Next(); e.Handled = true; }
        });
        // an agents tab pressed with Ctrl adds or removes its board (WOR-0150); the button's click reads the flag
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_vm is not null && (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<Button>().Any(x => x.DataContext is AgentBoardTab) == true)
                _vm.TabCtrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && _vm?.Shown is not null) { OpenFind(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        FindBox.TextChanged += (_, _) => { if (FindBar.IsVisible) Find.Find(FindBox.Text ?? ""); };
        FindBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Find.Previous(); else Find.Next();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) { CloseFind(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        FindNext.Click += (_, _) => Find.Next();
        FindPrevious.Click += (_, _) => Find.Previous();
        FindClose.Click += (_, _) => CloseFind();
        Find.Changed += () => FindCount.Text = Find.Search.Text;
        Pictures = new PictureInput(ComposeBox, SendArea, AttachPicture, () => _vm?.Shown);
    }

    /// <summary>Pictures pasted, dropped or picked into the send box (WOR-0400).</summary>
    public PictureInput Pictures { get; }

    /// <summary>Ctrl+F: opens the search bar over the chat (or takes focus back to it), its words selected.</summary>
    public void OpenFind()
    {
        if (!FindBar.IsVisible)
        {
            FindBar.IsVisible = true;
            if (!string.IsNullOrEmpty(FindBox.Text)) Find.Find(FindBox.Text);
        }
        FindBox.Focus();
        FindBox.SelectAll();
    }

    /// <summary>Escape: closes the search, its marks going with it, and gives the compose box the focus.</summary>
    public void CloseFind()
    {
        if (!FindBar.IsVisible) return;
        FindBar.IsVisible = false;
        Find.Close();
        ComposeBox.Focus();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) { _vm.PropertyChanged -= Changed; _vm.NewAgentStarted -= CloseNewAgent; }
        _vm = DataContext as AgentsViewModel;
        if (_vm is not null) { _vm.PropertyChanged += Changed; _vm.NewAgentStarted += CloseNewAgent; }
        _follow.Reset();
    }

    void CloseNewAgent() => NewAgentButton.Flyout?.Hide();

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AgentsViewModel.Shown)) return;
        _follow.Reset(); // another agent: start at its newest line
        if (FindBar.IsVisible) { FindBar.IsVisible = false; Find.Close(); } // its search was in the other chat
    }
}
