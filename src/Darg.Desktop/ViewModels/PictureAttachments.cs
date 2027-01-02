using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

public interface IPictureTarget
{
    bool Attach(string path);
    bool AttachBitmap(Bitmap image);
}

public sealed class PictureAttachments(IFileStore files, Func<string> pastedPath, Action<string> note) : IPictureTarget
{
    public ObservableCollection<AttachedImage> Items { get; } = [];
    public event Action? Changed;

    public bool Attach(string path)
    {
        using var image = Open(path);
        if (image is null)
        {
            note($"Not attached: {Path.GetFileName(path)} isn't a picture.");
            return false;
        }
        long size;
        try { size = files.Stamp(path).Length; } catch (Exception) { size = long.MaxValue; }
        var tooBig = size > AttachedImage.MaxBytes || Math.Max(image.PixelSize.Width, image.PixelSize.Height) > AttachedImage.MaxSide;
        if (MessageImages.IsImage(path) && !tooBig) return Add(path.Replace('\\', '/'));
        return AttachBitmap(image);
    }

    static Bitmap? Open(string path)
    {
        try { return new Bitmap(path); }
        catch (Exception) { return null; }
    }

    public bool AttachBitmap(Bitmap image)
    {
        try
        {
            var path = pastedPath();
            var (w, h) = (image.PixelSize.Width, image.PixelSize.Height);
            var scale = Math.Min(1.0, AttachedImage.MaxSide / (double)Math.Max(1, Math.Max(w, h)));
            if (scale < 1)
            {
                using var small = image.CreateScaledBitmap(new Avalonia.PixelSize(Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale))));
                small.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            else image.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return Add(path);
        }
        catch (Exception e)
        {
            note($"Couldn't attach the picture: {e.Message}");
            return false;
        }
    }

    bool Add(string path)
    {
        if (Items.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase))) return true;
        Items.Add(new AttachedImage(path, AttachedImage.Thumb(path, files)));
        Changed?.Invoke();
        return true;
    }

    public void Remove(AttachedImage? a)
    {
        if (a is null || !Items.Remove(a)) return;
        Changed?.Invoke();
    }

    public List<string> Take()
    {
        var paths = Items.Select(a => a.Path).ToList();
        if (paths.Count == 0) return paths;
        Items.Clear();
        Changed?.Invoke();
        return paths;
    }
}
