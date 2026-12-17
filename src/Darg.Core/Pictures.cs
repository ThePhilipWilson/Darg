using System.Text.RegularExpressions;

namespace Darg.Core.Platform;

public static class Pictures
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];
    public const string Folder = "images";

    public static bool IsImage(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string Add(string folder, string source, IFileStore files)
    {
        if (!files.Exists(source)) throw new InvalidOperationException($"No file at {source}.");
        if (!IsImage(source)) throw new InvalidOperationException("That isn't a picture (png, jpg, gif, bmp or webp).");
        var dir = Path.Combine(folder, Folder);
        files.CreateDirectory(dir);
        var stem = Regex.Replace(Path.GetFileNameWithoutExtension(source), @"[^\w\-]+", "-").Trim('-');
        if (stem.Length == 0) stem = "picture";
        var ext = Path.GetExtension(source).ToLowerInvariant();
        var name = stem + ext;
        for (var n = 2; files.Exists(Path.Combine(dir, name)); n++) name = $"{stem}-{n}{ext}";
        files.Copy(source, Path.Combine(dir, name));
        return $"{Folder}/{name}";
    }

    public static string? Resolve(string folder, string image)
    {
        image = image.Trim();
        if (image.Length == 0 || image.Contains("://")) return null;
        return Path.GetFullPath(Path.IsPathRooted(image) ? image : Path.Combine(folder, image));
    }

    static readonly Regex Md = new(@"!\[[^\]]*\]\(\s*<?([^)>\s]+)>?[^)]*\)", RegexOptions.Compiled);

    public static List<string> InDescription(string boardFolder, string description, IFileStore files) =>
        Md.Matches(description ?? "").Select(m => Resolve(boardFolder, Uri.UnescapeDataString(m.Groups[1].Value))).OfType<string>()
            .Where(p => IsImage(p) && files.Exists(p)).ToList();
}
