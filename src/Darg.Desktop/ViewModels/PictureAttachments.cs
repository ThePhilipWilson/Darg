using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>What a send box's pictures go into (<see cref="Views.PictureInput"/>): an agent's box (WOR-0400) or Fettle's
/// (WOR-0401).</summary>
public interface IPictureTarget
{
    /// <summary>A picture file picked or dropped; false when it isn't a picture.</summary>
    bool Attach(string path);
    /// <summary>A picture from the clipboard, or a drop that carried no file.</summary>
    bool AttachBitmap(Bitmap image);
}

/// <summary>The pictures waiting in a send box, sent with the next message as <c>[image: path]</c> lines
/// (<see cref="MessageImages"/>). <paramref name="pastedPath"/> says where a pasted picture is written; <paramref name="note"/>
/// says why one wasn't attached.</summary>
public sealed class PictureAttachments(Func<string> pastedPath, Action<string> note) : IPictureTarget
{
    public ObservableCollection<AttachedImage> Items { get; } = [];
    /// <summary>Raised when one is added or taken away, for a view model's HasAttachments.</summary>
    public event Action? Changed;

    /// <summary>A picture file: attached as it is, or as a PNG copy where <paramref name="pastedPath"/> says when Claude
    /// wouldn't take it as it is (another kind, or too big to send). False, and a note, when it isn't a picture.</summary>
    public bool Attach(string path)
    {
        using var image = Open(path);
        if (image is null)
        {
            note($"Not attached: {Path.GetFileName(path)} isn't a picture.");
            return false;
        }
        long size;
        try { size = new FileInfo(path).Length; } catch (Exception) { size = long.MaxValue; }
        var tooBig = size > AttachedImage.MaxBytes || Math.Max(image.PixelSize.Width, image.PixelSize.Height) > AttachedImage.MaxSide;
        if (MessageImages.IsImage(path) && !tooBig) return Add(path.Replace('\\', '/'));
        return AttachBitmap(image);
    }

    /// <summary>The picture at <paramref name="path"/>, which the caller disposes; null when it can't be read as one.</summary>
    static Bitmap? Open(string path)
    {
        try { return new Bitmap(path); }
        catch (Exception) { return null; }
    }

    /// <summary>A picture written as a PNG where <paramref name="pastedPath"/> says, scaled down to what Claude reads whole,
    /// and attached.</summary>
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
                small.Save(path);
            }
            else image.Save(path);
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
        Items.Add(new AttachedImage(path, AttachedImage.Thumb(path)));
        Changed?.Invoke();
        return true;
    }

    public void Remove(AttachedImage? a)
    {
        if (a is null || !Items.Remove(a)) return;
        Changed?.Invoke();
    }

    /// <summary>The pictures' paths, taken out of the box.</summary>
    public List<string> Take()
    {
        var paths = Items.Select(a => a.Path).ToList();
        if (paths.Count == 0) return paths;
        Items.Clear();
        Changed?.Invoke();
        return paths;
    }
}
