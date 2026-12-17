using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class NotesView : UserControl
{
    static NotesView() => RenameBox.Hook();

    public NotesView()
    {
        InitializeComponent();
        AddPicture.Click += async (_, _) =>
        {
            if (DataContext is NotesViewModel { Editor: { } editor } && await PicturePicker.Pick(this) is { } path) editor.SetPicture(path);
        };
        _ = new DragLift(this, Overlay, "postit", "wallcol",
            itemsOf: col => (col as NoteColumn)?.Notes.Cast<object>().ToList() ?? [],
            drop: (items, column, _) => { if (DataContext is NotesViewModel wall) wall.Move(items.OfType<NoteViewModel>().Select(n => n.Id), column); },
            click: (item, keys) => { if (DataContext is NotesViewModel wall && item is NoteViewModel n) wall.Click(n, keys); },
            ordered: false,
            carried: item => DataContext is NotesViewModel wall && item is NoteViewModel n ? wall.Carried(n) : [item]);
        _ = new DragLift(this, Overlay, "colhead", "wallstrip",
            itemsOf: _ => (DataContext as NotesViewModel)?.Columns.Where(c => c.IsEditable).Cast<object>().ToList() ?? [],
            drop: (items, _, before) => { if (DataContext is NotesViewModel wall && items.Count > 0 && items[0] is NoteColumn c) wall.DropColumn(c, before as NoteColumn); },
            click: (_, _) => { },
            horizontal: true);
        BoardView.ChipDoubleClicks(this);
        AddHandler(DoubleTappedEvent, (_, e) =>
        {
            if (e.Source is TextBlock { Tag: NoteColumn { IsEditable: true } col } t && t.Classes.Contains("wallname")) { col.StartRenameCommand.Execute(null); e.Handled = true; }
        });
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is not TextBox { Tag: NoteColumn col } box || !box.Classes.Contains("rename")) return;
            if (e.Key == Key.Enter) { col.CommitRenameCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape) { col.CancelRenameCommand.Execute(null); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PaperBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || DataContext is not NotesViewModel { Editor: { } editor }) return;
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { NewLine(PaperBox, backslash: false); return; }
            var caret = PaperBox.CaretIndex;
            var text = PaperBox.Text ?? "";
            if (caret > 0 && caret <= text.Length && text[caret - 1] == '\\' && PaperBox.SelectionStart == PaperBox.SelectionEnd)
                NewLine(PaperBox, backslash: true);
            else editor.SaveCommand.Execute(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (DataContext is not NotesViewModel wall || e.Source is TextBox) return;
            if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { wall.PickAllCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape && wall.HasPicked) { wall.ClearPicked(); e.Handled = true; }
        };
        DataContextChanged += (_, _) =>
        {
            if (_wall is not null) _wall.PropertyChanged -= WallChanged;
            _wall = DataContext as NotesViewModel;
            if (_wall is not null) _wall.PropertyChanged += WallChanged;
        };
    }

    NotesViewModel? _wall;

    void WallChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NotesViewModel.Editor) || _wall?.Editor is not { IsNew: true }) return;
        UiThreads.Real.Post(() => PaperBox.Focus(), UiPriority.Loaded);
    }

    static void NewLine(TextBox box, bool backslash)
    {
        if (backslash) { var caret = box.CaretIndex; box.SelectionStart = caret - 1; box.SelectionEnd = caret; }
        box.SelectedText = box.NewLine;
    }
}
