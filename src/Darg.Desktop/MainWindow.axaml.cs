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

    async System.Threading.Tasks.Task CheckThenClose(ViewModels.MainViewModel vm)
    {
        var leave = true;
        try
        {
            await vm.PushBeforeClosing();
            var runs = await vm.CheckBeforeClosing();
            if (runs.Any(r => r.Findings.Count > 0)) leave = await vm.AskLeaveAnyway(runs);
        }
        catch (Exception e)
        {
            Darg.Core.Platform.ExitLog.Write(_seams.InstanceFolder, $"the leaving check failed, closing anyway: {e.Message}", vm.Env, _seams.Files, _seams.Clock);
        }
        if (!leave) { _checking = false; return; }
        _closing = true;
        Close();
    }
    bool _byButton;
    bool _checking, _closing;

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
        Views.MarkdownView.SetLinks(this, new WindowLinks(vm));
        Activated +=(_, _) => vm.WindowActive = true;
        Deactivated += (_, _) => vm.WindowActive = false;
        vm.BringToFront += () =>
        {
            if (WindowState == Avalonia.Controls.WindowState.Minimized) WindowState = Avalonia.Controls.WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false;
        };
        Closing += (sender, e) =>
        {
            if (_closing) { vm.SaveAll(); return; }
            if (!_checking)
            {
                Darg.Core.Platform.ExitLog.Write(_seams.InstanceFolder, Darg.Core.Platform.ExitLog.Why(_byButton, e.CloseReason.ToString(),
                    e.IsProgrammatic, CloseWitness.AltDown(), CloseWitness.Front(vm.Processes, vm.Env)), vm.Env, _seams.Files, _seams.Clock);
                _byButton = false;
            }
            if (!vm.LeavingOnClose) { vm.SaveAll(); return; }
            if (_checking) { e.Cancel = true; return; }
            if (e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
            {
                vm.CheckAtShutdown();
                vm.SaveAll();
                return;
            }
            e.Cancel = true;
            _checking = true;
            _ = CheckThenClose(vm);
        };
        Closed += (_, _) =>
        {
            vm.Mascot.Close();
            _toasts.Clear();
            vm.Unhook();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                MaxButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        };

        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind == Avalonia.Input.PointerUpdateKind.XButton1Pressed) { vm.GoBack(); e.Handled = true; }
            else if (kind == Avalonia.Input.PointerUpdateKind.XButton2Pressed) { vm.GoForward(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

        Views.RightDragScroll.Attach(this);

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
        SizeChanged += (_, e) =>
        {
            var portrait = Views.Portrait.Is(e.NewSize, Views.Portrait.GetIsPortrait(this));
            Views.Portrait.SetIsPortrait(this, portrait);
            if (portrait == (ProjectTabRow.Parent == TabStrip)) return;
            if (portrait) { TitleBarDock.Children.Remove(ProjectTabRow); TabStrip.Children.Add(ProjectTabRow); }
            else { TabStrip.Children.Remove(ProjectTabRow); TitleBarDock.Children.Add(ProjectTabRow); }
            TabStrip.IsVisible = portrait;
        };
        SizeChanged += (_, _) => PlaceFettle(Views.Portrait.GetIsPortrait(this));
    }

    void TabClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Primitives.ToggleButton t) t.IsChecked = true;
    }

    void HideUsage() => UsageButton.Flyout?.Hide();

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

    void ClearFettleBoxClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => MascotBox.Focus();

    public Views.PictureInput? FettlePictures { get; private set; }

    void InitializeComponentState()
    {
        var vm = _vm;
        FettlePictures = new Views.PictureInput(MascotBox, FettleSendArea, FettleAttach, () => vm.Mascot);
        Views.TabDrag.Attach(ProjectTabs, vm.MoveProject);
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
        _follow = new Views.StickToBottom(MascotScroll, MascotToBottom);
        Views.MiddleScroll.On(MascotScroll);
        var putBubble = MoveByHeader(MascotBubble, MascotHeader, onShift: KeepWebClearOfFettle);
        var putStack = MoveByHeader(MascotStack, MascotCritter, dragFrom: 6, onShift: KeepWebClearOfFettle);
        _putFettleBack = () => { putBubble(); putStack(); };
        PlaceFettle(Views.Portrait.GetIsPortrait(this));
        MascotStack.LayoutUpdated += (_, _) => KeepWebClearOfFettle();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ViewModels.MainViewModel.Selected)) KeepWebClearOfFettle(); };
        Views.Beat.On(MascotCritter);
    }

    Action? _putFettleBack;
    bool _fettleInline;

    void PlaceFettle(bool inline)
    {
        if (inline == _fettleInline || _putFettleBack is null) return;
        _fettleInline = inline;
        _putFettleBack();
        MascotStack.Classes.Set("inline", inline);
        Grid.SetRow(MascotStack, inline ? 2 : 1);
        MascotStack.HorizontalAlignment = inline ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
        MascotStack.Margin = inline ? new Avalonia.Thickness(8, 0, 8, 6) : new Avalonia.Thickness(0, 0, 22, 78);
        MascotStack.Spacing = inline ? 4 : 10;
        MascotBubble.Width = inline ? double.NaN : 400;
        MascotBubble.HorizontalAlignment = inline ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
        MascotBubble.BoxShadow = inline ? default : Avalonia.Media.BoxShadows.Parse("0 14 40 0 #90000000");
        MascotHeader.Cursor = inline ? Avalonia.Input.Cursor.Default : new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeAll);
        MascotScroll.MaxHeight = inline ? 220 : 380;
        MascotCritter.HorizontalAlignment = inline ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Right;
        KeepWebClearOfFettle();
    }

    void KeepWebClearOfFettle()
    {
        if (_vm.Selected?.Artifacts is not { WebHost: { IsVisible: true } host } art) return;
        var inset = default(Avalonia.Thickness);
        var root = (Control)Content!;
        if (!_fettleInline && MascotStack.IsVisible && MascotStack.Bounds.Width > 0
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

    Action MoveByHeader(Control box, Control handle, double dragFrom = 0, Action? onShift = null)
    {
        var shift = new Avalonia.Media.TranslateTransform();
        if (onShift is not null) shift.Changed += (_, _) => onShift();
        box.RenderTransform = shift;
        Avalonia.Point? grabbed = null;
        var root = (Control)Content!;

        void Clamp()
        {
            if (!box.IsVisible || box.Bounds.Width <= 0 || (shift.X == 0 && shift.Y == 0)) return;
            var home = box.TranslatePoint(default, root) is { } p ? p - new Avalonia.Point(shift.X, shift.Y) : default;
            double w = root.Bounds.Width, h = root.Bounds.Height;
            shift.X = Math.Clamp(shift.X, -home.X, Math.Max(-home.X, w - box.Bounds.Width - home.X));
            shift.Y = Math.Clamp(shift.Y, -home.Y, Math.Max(-home.Y, h - box.Bounds.Height - home.Y));
        }

        bool OnControl(object? source) => source is Avalonia.Visual v &&
            (v as Control ?? v.FindAncestorOfType<Control>()) is { } c &&
            (c is Button or ComboBox or ListBoxItem || c.FindAncestorOfType<Button>() is not null || c.FindAncestorOfType<ComboBox>() is not null
                || c.FindAncestorOfType<ListBoxItem>() is not null || TopLevel.GetTopLevel(c) != this);

        bool dragging = dragFrom <= 0, moved = false;
        Avalonia.Point? pressedAt = null;
        handle.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_fettleInline || dragFrom <= 0 && OnControl(e.Source) || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            moved = false;
            if (dragFrom > 0)
            {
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
            if (moved) { e.Pointer.Capture(null); e.Handled = true; }
            else if (dragFrom <= 0) e.Pointer.Capture(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        handle.PointerCaptureLost += (_, _) => Drop();
        void ClampLater() => _vm.Ui.Post(Clamp, UiPriority.Background);
        box.SizeChanged += (_, _) => ClampLater();
        root.SizeChanged += (_, _) => ClampLater();
        return () => { shift.X = shift.Y = 0; grabbed = null; };
    }
}

sealed class WindowLinks(ViewModels.MainViewModel vm) : Views.IMarkdownLinks
{
    public bool OpenCard(string id) => vm.OpenCardLink(id);
    public bool OpenExternal(string target) => vm.Shell.Open(target);
    public bool OpenAgent(string id) => vm.OpenAgentLink(id);
    public bool OpenDoc(string link) => vm.OpenDocLink(link);
    public string? FindFile(string path) => vm.FindLinkedFile(path);
    public bool IsCardPrefix(string prefix) => vm.IsCardPrefix(prefix);
    public Darg.Core.Platform.IFileStore Files => vm.Files;
}
