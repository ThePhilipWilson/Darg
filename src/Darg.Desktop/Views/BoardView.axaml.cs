using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class BoardView : UserControl
{
    static BoardView() { RenameBox.Hook(); TileFit.Hook(); }

    void OnWithOpened(object? sender, EventArgs e)
    {
        if ((sender as Avalonia.Controls.Control)?.Tag is QueueViewModel q) q.RefreshWith();
    }

    void FillCardMenu(object? sender, Avalonia.Input.ContextRequestedEventArgs e)
    {
        for (var c = e.Source as Control; c is not null && c != this; c = c.GetVisualParent() as Control ?? c.Parent as Control)
            if (c is Border { ContextMenu: { } menu, DataContext: CardViewModel card } && c.Classes.Contains("tile"))
            {
                menu.ItemsSource = card.MoveTargets;
                return;
            }
    }

    void FollowPortrait()
    {
        if (DataContext is BoardViewModel b) b.Portrait = Portrait.GetIsPortrait(this);
    }

    void OnSwipe(object? sender, Avalonia.Input.SwipeGestureEventArgs e)
    {
        if (!Portrait.GetIsPortrait(this) || e.Source is not Visual v) return;
        var row = v.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<BoardViewModel>().FirstOrDefault();
        if (row is null) return;
        row.StepList(e.SwipeDirection is Avalonia.Input.SwipeDirection.Right ? -1 : 1);
        e.Handled = true;
    }

    public BoardView()
    {
        InitializeComponent();
        AddHandler(Avalonia.Input.InputElement.SwipeGestureEvent, OnSwipe);
        DataContextChanged += (_, _) => FollowPortrait();
        PropertyChanged += (_, e) => { if (e.Property == Portrait.IsPortraitProperty) FollowPortrait(); };
        AttachedToVisualTree += (_, _) => FollowPortrait();
        AddHandler(ContextRequestedEvent, FillCardMenu, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddCardPicture.Click += async (_, _) =>
        {
            if (DataContext is BoardViewModel { Editor: { } editor } && await PicturePicker.Pick(this) is { } path) editor.AddPicture(path);
        };
        _ = new DragLift(this, Overlay, "card", "list",
            itemsOf: list => (list as ListViewModel)?.Cards.Cast<object>().ToList() ?? (list as StateGroup)?.Cards.Cast<object>().ToList() ?? [],
            drop: (items, list, before) =>
            {
                if (list.StartsWith("queue:", StringComparison.Ordinal) && DataContext is BoardViewModel qb)
                    qb.Queues?.DropOnKey(list, items.OfType<CardViewModel>().Select(c => c.Id).ToList(), (before as CardViewModel)?.Id);
                else if (DataContext is BoardViewModel board && board.ListByKey(list) is { } l)
                {
                    board.Queues?.TakeOut(items.OfType<CardViewModel>().Select(c => c.Id).ToList());
                    l.Board.Drop(items.OfType<CardViewModel>().ToList(), l, (before as CardViewModel)?.Id);
                }
            },
            click: (item, keys) => { if (item is CardViewModel card) card.Board.Click(card, keys); },
            carried: item => item is CardViewModel card ? card.Board.Carried(card) : [item]);
        RowsScroll.SizeChanged += (_, _) => Fit();
        DataContextChanged += (_, _) => Fit();
        RowDividers(this);
        ColumnGrips(this);
        TabDrag.Attach(BoardTabs, (from, to) => (DataContext as BoardViewModel)?.MoveBoard(from, to), tabIsButton: true);
        TabDrag.Attach(QueueLanes, (from, to) => (DataContext as BoardViewModel)?.Queues?.Move(from, to), vertical: true,
            grip: v => v is Border b && b.Classes.Contains("queuegrip"));
        ChipDoubleClicks(this);
        AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) =>
        {
            if (DataContext is BoardViewModel b && (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<Button>().Any(x => x.DataContext is BoardTab) == true)
                b.TabCtrl = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(DoubleTappedEvent, (_, e) =>
        {
            if (e.Source is TextBlock { Tag: ListViewModel list } t && t.Classes.Contains("listname")) { list.StartRenameCommand.Execute(null); e.Handled = true; }
            else if (e.Source is TextBlock { Tag: QueueViewModel queue } q && q.Classes.Contains("queuename")) { queue.StartRenameCommand.Execute(null); e.Handled = true; }
        });
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || e.Source is not TextBox { Tag: QueueViewModel queue } box || !box.Classes.Contains("rename")) return;
            queue.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not BoardViewModel { Editor: { IsEnlarged: true } editor }) return;
            if (e.Key == Avalonia.Input.Key.Escape) editor.CloseEnlargedCommand.Execute(null);
            else if (e.Key is Avalonia.Input.Key.Right or Avalonia.Input.Key.Down) editor.StepEnlarged(1);
            else if (e.Key is Avalonia.Input.Key.Left or Avalonia.Input.Key.Up) editor.StepEnlarged(-1);
            else return;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is not TextBox { Tag: ListViewModel list } box || !box.Classes.Contains("rename")) return;
            if (e.Key == Avalonia.Input.Key.Enter) { list.CommitRenameCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Escape) { list.CancelRenameCommand.Execute(null); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (DataContext is not BoardViewModel board || e.Source is TextBox) return;
            if (e.Key == Avalonia.Input.Key.A && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) { board.PickAllCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Escape && board.HasPicked) { board.ClearPicked(); e.Handled = true; }
        };
    }

    void LightboxReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != Avalonia.Input.MouseButton.Left || DataContext is not BoardViewModel { Editor: { } editor }) return;
        editor.CloseEnlargedCommand.Execute(null);
        e.Handled = true;
    }

    void Fit()
    {
        if (DataContext is BoardViewModel board && RowsScroll.Bounds.Height > 0) board.RowsSpace = RowsScroll.Bounds.Height;
    }

    static void RowDividers(Control host)
    {
        BoardViewModel? row = null;
        double startY = 0, startH = 0;
        host.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("rowdivider")) is not { Tag: BoardViewModel r }
                || !e.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (e.ClickCount == 2) { r.ResetRowHeightCommand.Execute(null); return; }
            row = r;
            startY = e.GetPosition(host).Y;
            startH = r.RowHeight;
            e.Pointer.Capture(host);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        host.AddHandler(Avalonia.Input.InputElement.PointerMovedEvent, (_, e) =>
        {
            if (row is null) return;
            row.ResizeRow(startH + e.GetPosition(host).Y - startY, save: false);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        host.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (row is null) return;
            row.ResizeRow(startH + e.GetPosition(host).Y - startY, save: true);
            row = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        host.AddHandler(Avalonia.Input.InputElement.PointerCaptureLostEvent, (_, _) =>
        {
            if (row is null) return;
            row.ResizeRow(row.RowHeight, save: true);
            row = null;
        });
    }

    static void ColumnGrips(Control host)
    {
        ListViewModel? list = null;
        double startX = 0, startW = 0;
        host.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("colgrip")) is not { Tag: ListViewModel l }
                || !e.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (e.ClickCount == 2) { l.ResetWidthCommand.Execute(null); return; }
            list = l;
            startX = e.GetPosition(host).X;
            startW = l.Width;
            e.Pointer.Capture(host);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        host.AddHandler(Avalonia.Input.InputElement.PointerMovedEvent, (_, e) =>
        {
            if (list is null) return;
            list.Resize(startW + e.GetPosition(host).X - startX, save: false);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        host.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (list is null) return;
            list.Resize(startW + e.GetPosition(host).X - startX, save: true);
            list = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        host.AddHandler(Avalonia.Input.InputElement.PointerCaptureLostEvent, (_, _) =>
        {
            if (list is null) return;
            list.Resize(list.Width, save: true);
            list = null;
        });
    }

    internal static void ChipDoubleClicks(Control host) =>
        host.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) =>
        {
            var chip = (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<Button>()
                .Select(b => b.DataContext).OfType<LabelChip>().FirstOrDefault();
            if (chip is null) return;
            if (e.ClickCount % 2 == 1) chip.PressStarts(); else chip.DoubleClick();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
}

static class RenameBox
{
    static bool _hooked;
    static readonly List<IDisposable> Subscriptions = [];
    public static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        Subscriptions.Add(Visual.IsVisibleProperty.Changed.AddClassHandler<TextBox>((box, e) => { if (e.NewValue is true) Grab(box); }));
        Subscriptions.Add(Control.LoadedEvent.AddClassHandler<TextBox>((box, _) => { if (box.IsVisible) Grab(box); }));
    }

    static void Grab(TextBox box)
    {
        if (!box.Classes.Contains("rename")) return;
        UiThreads.Real.Post(() => { if (box.IsEffectivelyVisible) { box.Focus(); box.SelectAll(); } }, UiPriority.Input);
    }
}
