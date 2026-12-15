using Avalonia.Controls;
using Avalonia;
using System;
using System.Linq;
using Avalonia.VisualTree;

namespace Darg.Desktop;

public sealed partial class MainWindow : Window, IDisposable
{
    void OnMinimize(object? s, Avalonia.Interactivity.RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMaximize(object? s, Avalonia.Interactivity.RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void OnClose(object? s, Avalonia.Interactivity.RoutedEventArgs e) { _byButton = true; Close(); }

    /// <summary>The push a close waits on (AUT-0005), then the close itself, whether it went or not.</summary>
    async System.Threading.Tasks.Task PushThenClose(ViewModels.MainViewModel vm)
    {
        try { await vm.PushBeforeClosing(); }
        catch (Exception e) when (e is System.IO.IOException or InvalidOperationException) { }
        if (_pushed) return; // closed again meanwhile: gone already
        _pushing = false;
        _pushed = true;
        Close();
    }
    bool _byButton; // the close came from the title bar's own × (WOR-0258)
    // AUT-0005: a close waits up to 10 s for each synced .darg to be pushed, then closes for real
    bool _pushing, _pushed;

    readonly ViewModels.MainViewModel _vm;
    public void Dispose() => _vm.Dispose();
    Views.StickToBottom? _follow;

    readonly IToasts _toasts;

    readonly DesktopSeams _seams;
    internal DesktopSeams Services => _seams;

    public MainWindow(DesktopSeams seams)
    {
        _seams = seams;
        InitializeComponent();
        _toasts = seams.Toasts;
        Views.Dictation.SetAudio(this, seams.Audio);
        var vm = _vm = new ViewModels.MainViewModel(seams);
        DataContext = vm;
        // card links in any transcript or doc open the card (WOR-0158)
        Views.MarkdownView.OpenExternal = vm.Shell.Open;
        Views.MarkdownView.OpenCard = vm.OpenCardLink;
        Views.MarkdownView.OpenAgent = vm.OpenAgentLink; // agent links open the agent on the Agents page (WOR-0287)
        Views.MarkdownView.OpenDoc = vm.OpenDocLink; // md links in transcripts open in Docs (WOR-0192)
        Views.MarkdownView.FindFile = vm.FindLinkedFile; // a backticked report path opens it (WOR-0261)
        Views.MarkdownView.IsCardPrefix = vm.IsCardPrefix;
        Activated +=(_, _) => vm.WindowActive = true;
        Deactivated += (_, _) => vm.WindowActive = false;
        vm.BringToFront += () =>
        {
            if (WindowState == Avalonia.Controls.WindowState.Minimized) WindowState = Avalonia.Controls.WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false; // Windows won't always let a background app take focus; this at least raises it
        };
        Closing += (sender, e) =>
        {
            if (_pushing) { _pushed = true; return; } // closed again while pushing: close now, as asked; the commits stay to push
            // what asked the window to close goes to exits.log first, so a close that hangs still says (WOR-0258); the close
            // that follows the push below was asked for already
            if (!_pushed)
                Darg.Core.Platform.ExitLog.Write(_seams.InstanceFolder, Darg.Core.Platform.ExitLog.Why(_byButton, e.CloseReason.ToString(),
                    e.IsProgrammatic, CloseWitness.AltDown(), CloseWitness.Front(vm.Processes, vm.Env)), vm.Env);
            _byButton = false;
            vm.SaveAll();
            // AUT-0005, the close Question: commit at once, push with "Pushing…" showing for up to 10 s, then close anyway.
            // A shutdown (Windows', or ⟳ Restart's, which pushed first) can't be held, so it goes as it is.
            if (_pushed || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown || !vm.PushesOnClose) return;
            e.Cancel = true;
            _pushing = true;
            _ = PushThenClose(vm);
        };
        Closed += (_, _) =>
        {
            vm.Mascot.Close(); // Fettle's spare session (WOR-0235)
            _toasts.Clear();
            // nothing static keeps this window once it's closed (WOR-0226)
            vm.Unhook();
            if (Views.MarkdownView.OpenCard?.Target == vm) Views.MarkdownView.OpenCard = null;
            if (Views.MarkdownView.OpenExternal?.Target == vm.Shell) Views.MarkdownView.OpenExternal = null;
            if (Views.MarkdownView.OpenAgent?.Target == vm) Views.MarkdownView.OpenAgent = null;
            if (Views.MarkdownView.OpenDoc?.Target == vm) Views.MarkdownView.OpenDoc = null;
            if (Views.MarkdownView.FindFile?.Target == vm) Views.MarkdownView.FindFile = null;
            if (Views.MarkdownView.IsCardPrefix?.Target == vm) Views.MarkdownView.IsCardPrefix = null;
        };
        // the maximize button shows "restore" while maximized
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                MaxButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        };

        // the mouse's back and forward buttons walk where you've been (WOR-0052); caught on the way down,
        // so no list or box under the pointer can keep them. A web view is a native window of its own:
        // over the site preview they go back and forward in its pages instead.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind == Avalonia.Input.PointerUpdateKind.XButton1Pressed) { vm.GoBack(); e.Handled = true; }
            else if (kind == Avalonia.Input.PointerUpdateKind.XButton2Pressed) { vm.GoForward(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

        Views.RightDragScroll.Attach(this); // right-button drag scrolls the view under the pointer (WOR-0250)

        // the chat keeps to its newest line as it grows (Views.StickToBottom), whichever chat it is and
        // however it got there; opening the bubble or switching chats starts at the bottom
        vm.Mascot.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewModels.MascotViewModel.Open) && vm.Mascot.Open)
            {
                _follow?.Reset();
                _vm.Ui.Post(() => MascotBox.Focus());
            }
            if (e.PropertyName == nameof(ViewModels.MascotViewModel.Items)) _follow?.Reset();
        };
        InitializeComponentState();
    }

    /// <summary>What hangs on the window's named parts. Kept apart from the constructor for a live copy
    /// (tools/live.ps1, WOR-0126): HotAvalonia makes the parts anew when it reloads MainWindow.axaml and then
    /// calls a method of this name, while the constructor never runs again. Wiring that hangs on the window
    /// itself or on the view model stays in the constructor, so it isn't doubled.</summary>
    // a ToggleButton flips itself on click and its one-way binding doesn't push again when the tab is already
    // the shown one, so a click on the open tab cleared its highlight (WOR-0134): a tab is never unchecked by a click
    void TabClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Primitives.ToggleButton t) t.IsChecked = true;
    }

    void HideUsage() => UsageButton.Flyout?.Hide();

    /// <summary>WOR-0256: 📷 in Fettle's box draws this window to a PNG and attaches it to the message.</summary>
    void FettleShotClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _vm.Mascot.AttachScreenshot(path =>
        {
            var size = new PixelSize(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
            bmp.Render(this);
            bmp.Save(path);
        });
        MascotBox.Focus();
    }

    // WOR-0190: the ✕ beside Fettle's box clears it (the command) and puts the cursor back in it
    void ClearFettleBoxClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => MascotBox.Focus();

    /// <summary>Pictures into Fettle's box (WOR-0401): Ctrl+V, a drop on its send area, 📎.</summary>
    public Views.PictureInput? FettlePictures { get; private set; }

    void InitializeComponentState()
    {
        var vm = _vm;
        FettlePictures = new Views.PictureInput(MascotBox, FettleSendArea, FettleAttach, () => vm.Mascot);
        Views.TabDrag.Attach(ProjectTabs, vm.MoveProject);
        // WOR-0267: the wheel scrolls the tab strip sideways (it has no scrollbar), and the picked tab is kept in view
        ProjectTabs.PointerWheelChanged += (_, e) =>
        {
            var sv = ProjectTabs.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (sv is null || sv.Extent.Width <= sv.Viewport.Width) return;
            var d = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            sv.Offset = sv.Offset.WithX(Math.Clamp(sv.Offset.X - d * 60, 0, sv.Extent.Width - sv.Viewport.Width));
            e.Handled = true;
        };
        ProjectTabs.SelectionChanged += (_, _) =>
        {
            if (ProjectTabs.SelectedItem is { } picked) ProjectTabs.ScrollIntoView(picked);
        };
        if (RestartButton.Flyout is Flyout restart)
            restart.Opening += (_, _) =>
            {
                if (restart.Content is Control c) c.DataContext = vm.Restart;
                vm.Restart.Refresh();
            };
        // WOR-0249: the usage bar's breakdown reads the ledger as it opens, and closes when a row opens what it names
        if (UsageButton.Flyout is Flyout usage)
        {
            usage.Opening += (_, _) =>
            {
                if (usage.Content is Control c) c.DataContext = vm.Usage.Breakdown;
                vm.Usage.Breakdown.Load();
            };
            vm.Usage.Breakdown.Opened -= HideUsage;
            vm.Usage.Breakdown.Opened += HideUsage;
        }
        MaxButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        // Fettle's chat follows its newest line (Enter in its box is EnterSends', in the XAML)
        _follow = new Views.StickToBottom(MascotScroll, MascotToBottom);
        Views.MiddleScroll.On(MascotScroll);
        MoveByHeader(MascotBubble, MascotHeader, onShift: KeepWebClearOfFettle);
        // Fettle himself moves too: drag the critter (a click still opens the box) and the box goes with it
        MoveByHeader(MascotStack, MascotCritter, dragFrom: 6, onShift: KeepWebClearOfFettle);
        MascotStack.LayoutUpdated += (_, _) => KeepWebClearOfFettle();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ViewModels.MainViewModel.Selected)) KeepWebClearOfFettle(); };
        Views.Beat.On(MascotCritter); // WOR-0333: blinks now and then rather than animating forever
    }

    /// <summary>WOR-0480: a web view is a native window, so Fettle can't draw over the artifact page. While the Artifacts
    /// section shows, the page is kept clear of Fettle's critter and box by a margin on the side Fettle sits on.</summary>
    void KeepWebClearOfFettle()
    {
        if (_vm.Selected?.Artifacts is not { WebHost: { IsVisible: true } host } art) return;
        var inset = default(Avalonia.Thickness);
        var root = (Control)Content!;
        if (MascotStack.IsVisible && MascotStack.Bounds.Width > 0
            && MascotStack.TranslatePoint(default, root) is { } at && host.TranslatePoint(default, root) is { } origin)
        {
            var fettle = new Avalonia.Rect(at, MascotStack.Bounds.Size).Inflate(8);
            var area = new Avalonia.Rect(origin, host.Bounds.Size);
            if (fettle.Intersects(area))
                inset = fettle.Center.X >= area.Center.X
                    ? new Avalonia.Thickness(0, 0, Math.Min(area.Right - fettle.X, area.Width * 0.6), 0)
                    : new Avalonia.Thickness(Math.Min(fettle.Right - area.X, area.Width * 0.6), 0, 0, 0);
        }
        if (art.WebInset != inset) art.WebInset = inset;
    }

    /// <summary>Drag <paramref name="handle"/> to move <paramref name="box"/> anywhere in the window (its
    /// buttons and lists still work as before); a double-click on the handle puts it back where it started.
    /// The box stays wholly inside the window, also when it or the window changes size.</summary>
    void MoveByHeader(Control box, Control handle, double dragFrom = 0, Action? onShift = null)
    {
        var shift = new Avalonia.Media.TranslateTransform();
        if (onShift is not null) shift.Changed += (_, _) => onShift();
        box.RenderTransform = shift;
        Avalonia.Point? grabbed = null; // pointer position in the window when the drag began, less the shift then
        var root = (Control)Content!;

        // keep the box inside the window: its laid-out place (without the shift) plus the shift
        void Clamp()
        {
            if (!box.IsVisible || box.Bounds.Width <= 0 || (shift.X == 0 && shift.Y == 0)) return; // home is always in view
            var home = box.TranslatePoint(default, root) is { } p ? p - new Avalonia.Point(shift.X, shift.Y) : default;
            double w = root.Bounds.Width, h = root.Bounds.Height;
            shift.X = Math.Clamp(shift.X, -home.X, Math.Max(-home.X, w - box.Bounds.Width - home.X));
            shift.Y = Math.Clamp(shift.Y, -home.Y, Math.Max(-home.Y, h - box.Bounds.Height - home.Y));
        }

        // a dropdown's items live in a popup, not under the ComboBox in the visual tree, so a press on one reaches this
        // handle by the logical tree: check for the popup's own root or a list item too (WOR-0130)
        bool OnControl(object? source) => source is Avalonia.Visual v &&
            (v as Control ?? v.FindAncestorOfType<Control>()) is { } c &&
            (c is Button or ComboBox or ListBoxItem || c.FindAncestorOfType<Button>() is not null || c.FindAncestorOfType<ComboBox>() is not null
                || c.FindAncestorOfType<ListBoxItem>() is not null || TopLevel.GetTopLevel(c) != this);

        bool dragging = dragFrom <= 0, moved = false;
        Avalonia.Point? pressedAt = null;
        handle.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (dragFrom <= 0 && OnControl(e.Source) || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            moved = false;
            if (dragFrom > 0)
            {
                // a button as the handle: a press may still be a click, so it is a drag only once it travels
                pressedAt = e.GetPosition(root);
                grabbed = pressedAt - new Avalonia.Point(shift.X, shift.Y);
                dragging = false;
                return;
            }
            if (e.ClickCount == 2) { shift.X = shift.Y = 0; grabbed = null; e.Handled = true; return; }
            grabbed = e.GetPosition(root) - new Avalonia.Point(shift.X, shift.Y);
            e.Pointer.Capture(handle);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        handle.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (grabbed is not { } g) return;
            if (!dragging)
            {
                var d = e.GetPosition(root) - pressedAt!.Value;
                if (Math.Abs(d.X) + Math.Abs(d.Y) < dragFrom) return;
                dragging = moved = true;
                e.Pointer.Capture(handle);
            }
            var at = e.GetPosition(root) - g;
            shift.X = at.X; shift.Y = at.Y;
            Clamp();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void Drop() => grabbed = null;
        handle.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (grabbed is null) return;
            Drop();
            if (moved) { e.Pointer.Capture(null); e.Handled = true; } // a drag is not a click
            else if (dragFrom <= 0) e.Pointer.Capture(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        handle.PointerCaptureLost += (_, _) => Drop();
        // after a resize, wait for layout to settle: mid-layout the box's place is still the old one
        // (opening the box widens its panel, which moved it 300px left before this waited)
        void ClampLater() => _vm.Ui.Post(Clamp, UiPriority.Background);
        box.SizeChanged += (_, _) => ClampLater();
        root.SizeChanged += (_, _) => ClampLater();
    }
}
