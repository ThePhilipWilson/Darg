using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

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
        e.Handled = true;
        _ = PasteFrom(clipboard);
    }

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
            finally { bitmap?.Dispose(); }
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
