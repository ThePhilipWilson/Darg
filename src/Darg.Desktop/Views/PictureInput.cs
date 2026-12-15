using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

/// <summary>Pictures into an agent's send box (WOR-0400): Ctrl+V of a picture (or of picture files copied in Explorer)
/// attaches it rather than pasting nothing, a picture file dropped on the send area attaches it, and 📎 picks files.
/// Each lands in the agent's <see cref="AgentViewModel.Attachments"/> (or Fettle's, WOR-0401: any <see cref="IPictureTarget"/>),
/// shown as thumbnails and sent with the next message.
/// A paste with no picture on the clipboard pastes its text as before.</summary>
public sealed class PictureInput
{
    readonly TextBox _box;
    readonly Func<IPictureTarget?> _agent;
    bool _passThrough;

    public PictureInput(TextBox box, Control dropArea, Button? pick, Func<IPictureTarget?> agent)
    {
        _box = box;
        _agent = agent;
        box.AddHandler(TextBox.PastingFromClipboardEvent, OnPasting, RoutingStrategies.Bubble);
        DragDrop.AddDragOverHandler(dropArea, (_, e) =>
        {
            e.DragEffects = _agent() is not null && HasPicture(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(dropArea, (_, e) =>
        {
            if (_agent() is not { } a) return;
            e.Handled = Take(a, e.DataTransfer.TryGetFiles(), e.DataTransfer.TryGetBitmap()) > 0;
        });
        if (pick is not null) pick.Click += async (_, _) => await Pick();
    }

    void OnPasting(object? sender, RoutedEventArgs e)
    {
        if (_passThrough || _agent() is null || TopLevel.GetTopLevel(_box)?.Clipboard is not { } clipboard) return;
        e.Handled = true; // what the clipboard holds is read below, which is async: its text is pasted then if it holds no picture
        _ = PasteFrom(clipboard);
    }

    /// <summary>The clipboard's pictures into the box's agent; with none, its text pasted as the box would have.</summary>
    public async Task<int> PasteFrom(IClipboard clipboard)
    {
        var taken = 0;
        if (_agent() is { } a)
        {
            IStorageItem[]? files = null;
            Bitmap? bitmap = null;
            try { files = await clipboard.TryGetFilesAsync(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"PictureInput: {swallowed.Message}"); }
            if (files is not { Length: > 0 } || !files.Any(f => MessageImages.IsImage(f.TryGetLocalPath()) || IsBitmapFile(f.TryGetLocalPath())))
                try { bitmap = await clipboard.TryGetBitmapAsync(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"PictureInput: {swallowed.Message}"); }
            try { taken = Take(a, files, bitmap); }
            finally { bitmap?.Dispose(); } // the clipboard's picture is this method's: an attached copy was written as a PNG
        }
        if (taken == 0)
        {
            _passThrough = true;
            try { _box.Paste(); } finally { _passThrough = false; }
        }
        return taken;
    }

    async Task Pick()
    {
        if (_agent() is not { } a || TopLevel.GetTopLevel(_box)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Attach pictures",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp"] }, FilePickerFileTypes.All],
        });
        Take(a, [.. files], null);
        _box.Focus();
    }

    /// <summary>Attach the picture files among <paramref name="files"/>, else <paramref name="bitmap"/>; how many.</summary>
    static int Take(IPictureTarget agent, IStorageItem[]? files, Bitmap? bitmap)
    {
        var taken = 0;
        foreach (var f in files ?? [])
            if (f.TryGetLocalPath() is { } path && (MessageImages.IsImage(path) || IsBitmapFile(path)) && agent.Attach(path)) taken++;
        if (taken == 0 && bitmap is not null && agent.AttachBitmap(bitmap)) taken++;
        return taken;
    }

    static bool IsBitmapFile(string? path) => path is not null && Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase);

    static bool HasPicture(IDataTransfer data) =>
        data.Contains(DataFormat.Bitmap) || (data.TryGetFiles() ?? []).Any(f => MessageImages.IsImage(f.TryGetLocalPath()) || IsBitmapFile(f.TryGetLocalPath()));
}
