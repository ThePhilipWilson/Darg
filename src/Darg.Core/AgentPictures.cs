using System.Security.Cryptography;
using System.Text;

namespace Darg.Core.Agents;

public static class AgentPictures
{
    public const string FolderName = "previews";

    public static string Folder(string agentFolder) => Path.Combine(agentFolder, FolderName);

    public static bool Full(string storeFolder)
    {
        FileReads.Note("full pictures", storeFolder);
        return AgentStore.PlaceOf(storeFolder) is { ProjectId: { } id } place
            && ProjectData.Projects(place.Instance).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))?.FullPictures == true;
    }

    public static string NewName(TimeProvider? clock = null) => $"{(clock ?? TimeProvider.System).GetLocalNow():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png";

    public static string CopyName(string original, bool full = false, string? size = null)
    {
        var key = Path.GetFullPath(original).Replace('\\', '/').ToLowerInvariant();
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..10].ToLowerInvariant();
        var stem = new string(Path.GetFileNameWithoutExtension(original).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
        if (stem.Length > 40) stem = stem[..40];
        var ext = full ? Path.GetExtension(original).ToLowerInvariant() : ".png";
        var tag = full || string.IsNullOrEmpty(size) ? "" : "-" + size;
        return $"copy-{hash}-{stem}{tag}{ext}";
    }

    public static bool NeedsCopy(string path, string agentFolder, PathTokens tokens)
    {
        if (Under(path, agentFolder)) return false;
        var token = tokens.Tokenise(path);
        if (token.StartsWith("{darg}", StringComparison.Ordinal)) return false;
        if (token.StartsWith("{repo:", StringComparison.Ordinal) && Repo.Tracks(path)) return false;
        return true;
    }

    public static bool Under(string path, string folder)
    {
        string N(string p) => Path.GetFullPath(p).Replace('\\', '/').TrimEnd('/');
        try
        {
            var (p, f) = (N(path), N(folder));
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return p.Equals(f, cmp) || p.StartsWith(f + "/", cmp);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public static string Rebase(string path, string from, string to)
    {
        if (!Under(path, from)) return path;
        var rest = Path.GetFullPath(path)[Path.TrimEndingDirectorySeparator(Path.GetFullPath(from)).Length..].TrimStart('\\', '/');
        return rest.Length == 0 ? to : Path.Combine(to, rest);
    }

    public static AgentRecord Rebase(AgentRecord r, string from, string to)
    {
        for (var i = 0; i < r.Items.Count; i++)
            if (r.Items[i] is { HasPictures: true } item) r.Items[i] = item.MapPictures(p => Rebase(p, from, to));
        return r;
    }

    public static void Move(IFileStore files, string fromAgentFolder, string toAgentFolder)
    {
        var from = Folder(fromAgentFolder);
        if (!files.DirectoryExists(from)) return;
        var to = Folder(toAgentFolder);
        DargSync.Deleting(from);
        try
        {
            files.CreateDirectory(to);
            foreach (var file in files.Files(from))
            {
                var dest = Path.Combine(to, Path.GetFileName(file));
                if (files.Exists(dest)) continue;
                try { files.Move(file, dest, false); }
                catch (IOException) { try { files.Copy(file, dest); } catch (IOException) { } }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static (int Moved, int Deleted, long Bytes) MoveInstancePreviews(IFileStore files, string instance, IEnumerable<string> stores, IEnumerable<string> unread)
    {
        var old = Path.Combine(instance, FolderName);
        if (!files.DirectoryExists(old)) return (0, 0, 0);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var store in stores.Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var r in AgentStore.List(store))
        {
            var dest = Folder(AgentStore.AgentFolder(store, r.Id));
            var changed = false;
            string Repoint(string p)
            {
                if (!Under(p, old)) return p;
                var target = Path.Combine(dest, Path.GetFileName(p));
                try
                {
                    if (!files.Exists(target))
                    {
                        if (!files.Exists(p)) return p;
                        files.CreateDirectory(dest);
                        files.Copy(p, target);
                    }
                    moved.Add(Path.GetFullPath(p));
                    changed = true;
                    return target;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { keep.Add(Path.GetFullPath(p)); return p; }
            }
            for (var i = 0; i < r.Items.Count; i++)
                if (r.Items[i] is { HasPictures: true } item) r.Items[i] = item.MapPictures(Repoint);
            if (!changed) continue;
            try { AgentStore.Save(store, r); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                foreach (var it in r.Items) foreach (var p in Paths(it)) if (Under(p, dest)) keep.Add(Path.Combine(old, Path.GetFileName(p)));
            }
        }
        var names = string.Join("\n", unread);
        int deleted = 0;
        long bytes = 0;
        foreach (var file in files.Files(old, "*", true))
        {
            var full = Path.GetFullPath(file);
            if (keep.Contains(full) || names.Contains(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var size = files.Stamp(file).Length;
                files.Delete(file);
                if (!moved.Contains(full)) { deleted++; bytes += size; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try
        {
            foreach (var dir in Below(files, old).OrderByDescending(d => d.Length))
                if (files.IsEmpty(dir)) files.DeleteFolder(dir);
            if (files.IsEmpty(old)) files.DeleteFolder(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (moved.Count, deleted, bytes);
    }

    static IEnumerable<string> Below(IFileStore files, string folder)
    {
        foreach (var dir in files.Folders(folder))
        {
            yield return dir;
            foreach (var deeper in Below(files, dir)) yield return deeper;
        }
    }

    static IEnumerable<string> Paths(ItemRecord i)
    {
        if (i.ImagePath is not null) yield return i.ImagePath;
        foreach (var p in i.Images ?? []) yield return p;
        if (i.ImageCopy is not null) yield return i.ImageCopy;
        foreach (var p in i.ImageCopies ?? []) if (p is not null) yield return p;
    }
}
