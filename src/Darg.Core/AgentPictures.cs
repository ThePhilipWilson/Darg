using System.Security.Cryptography;
using System.Text;

namespace Darg.Core.Agents;

/// <summary>The pictures an agent's transcript shows travel with it (AGE-0004). Images a tool sent back as bytes are
/// written into the agent's own <c>previews/</c> folder (<see cref="AgentStore.PicturesFolder"/>), which goes wherever its
/// record goes. A picture the transcript points at stays where it is, and its path is stored as a token
/// (<see cref="PathTokens"/>); when it is one another machine won't have (<see cref="NeedsCopy"/>), a copy is kept in
/// <c>previews/</c> too, the size the transcript shows it, and shown in its place where the original isn't (the plan's
/// answer, Philip 2026-11-24: a thumbnail, saying which machine holds the original; a project can keep the full file
/// instead, <see cref="ProjectConfig.FullPictures"/>, for one that commits its .darg through LFS).</summary>
public static class AgentPictures
{
    public const string FolderName = "previews";

    /// <summary>An agent folder's pictures.</summary>
    public static string Folder(string agentFolder) => Path.Combine(agentFolder, FolderName);

    /// <summary>Whether the project whose store this is keeps whole copies (<see cref="ProjectConfig.FullPictures"/>).</summary>
    public static bool Full(string storeFolder)
    {
        FileReads.Note("full pictures", storeFolder); // reads the instance's project list: never on the UI thread (WOR-0358)
        return AgentStore.PlaceOf(storeFolder) is { ProjectId: { } id } place
            && ProjectData.Projects(place.Instance).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))?.FullPictures == true;
    }

    /// <summary>A file name for an image a tool sent back.</summary>
    public static string NewName() => $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png";

    /// <summary>The copy's file name for an original: the same original always gets the same name (so showing it twice
    /// makes one copy), two originals with one name get two. A thumbnail's name carries its <paramref name="size"/>
    /// ("520x335"), so a Read showing a picture 520 wide and a script's step showing it 260 high each keep the copy the
    /// size it shows rather than whichever came first.</summary>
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

    /// <summary>Whether a picture the transcript points at needs a copy kept with the agent to show on another machine.
    /// The class: anything a clone of the project and its synced .darg won't hold. Not needed for a file in the agent's
    /// own folder, anywhere in the project's .darg (it syncs), or one git tracks in a project repo (a clone has it).
    /// Needed for one outside the project's folders (a Forge output on D:, a screenshot in Pictures, the instance folder,
    /// the home folder), and for one in a repo that git doesn't track: ignored (.shots, build output), untracked, or in a
    /// worktree's ignored files. Runs git: keep it off the UI thread.</summary>
    public static bool NeedsCopy(string path, string agentFolder, PathTokens tokens)
    {
        if (Under(path, agentFolder)) return false;
        var token = tokens.Tokenise(path);
        if (token.StartsWith("{darg}", StringComparison.Ordinal)) return false;
        if (token.StartsWith("{repo:", StringComparison.Ordinal) && Repo.Tracks(path)) return false;
        return true;
    }

    /// <summary><paramref name="path"/> is <paramref name="folder"/> or inside it, in any spelling of the separators.</summary>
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

    /// <summary>A path under <paramref name="from"/> as the same path under <paramref name="to"/>; any other as it is.</summary>
    public static string Rebase(string path, string from, string to)
    {
        if (!Under(path, from)) return path;
        var rest = Path.GetFullPath(path)[Path.TrimEndingDirectorySeparator(Path.GetFullPath(from)).Length..].TrimStart('\\', '/');
        return rest.Length == 0 ? to : Path.Combine(to, rest);
    }

    /// <summary>Every picture path of <paramref name="r"/> that was in one agent folder now in another, in place on the
    /// record (its items replaced, never changed).</summary>
    public static AgentRecord Rebase(AgentRecord r, string from, string to)
    {
        for (var i = 0; i < r.Items.Count; i++)
            if (r.Items[i] is { HasPictures: true } item) r.Items[i] = item.MapPictures(p => Rebase(p, from, to));
        return r;
    }

    /// <summary>An agent's pictures from its folder in one store into its folder in another, merging with any there.
    /// A file that can't move (held open) is copied and left.</summary>
    public static void Move(string fromAgentFolder, string toAgentFolder)
    {
        var from = Folder(fromAgentFolder);
        if (!Directory.Exists(from)) return;
        var to = Folder(toAgentFolder);
        DargSync.Deleting(from);
        try
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
            {
                var dest = Path.Combine(to, Path.GetFileName(file));
                if (File.Exists(dest)) continue;
                try { File.Move(file, dest); }
                catch (IOException) { try { File.Copy(file, dest); } catch (IOException) { } }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The previews Darg kept in <c>&lt;instance&gt;/previews</c> before AGE-0004: each one a saved agent in
    /// <paramref name="stores"/> points at is copied into that agent's own folder (each agent its own copy, so two pointing
    /// at one file both keep it) and its record repointed and saved; the rest are deleted (the plan's answer, Philip
    /// 2026-11-24), except any whose copy failed and any a record that wouldn't read still names
    /// (<paramref name="unread"/>, the text of the files left unread). Returns how many moved, how many went and their size.</summary>
    public static (int Moved, int Deleted, long Bytes) MoveInstancePreviews(string instance, IEnumerable<string> stores, IEnumerable<string> unread)
    {
        var old = Path.Combine(instance, FolderName);
        if (!Directory.Exists(old)) return (0, 0, 0);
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
                    if (!File.Exists(target))
                    {
                        if (!File.Exists(p)) return p; // gone already: nothing to show either way
                        Directory.CreateDirectory(dest);
                        File.Copy(p, target);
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
                // not repointed: the originals it names have to stay
                foreach (var it in r.Items) foreach (var p in Paths(it)) if (Under(p, dest)) keep.Add(Path.Combine(old, Path.GetFileName(p)));
            }
        }
        var names = string.Join("\n", unread);
        int deleted = 0;
        long bytes = 0;
        foreach (var file in Directory.GetFiles(old, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (keep.Contains(full) || names.Contains(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var size = new FileInfo(file).Length;
                File.Delete(file);
                if (!moved.Contains(full)) { deleted++; bytes += size; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try
        {
            foreach (var dir in Directory.GetDirectories(old, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (moved.Count, deleted, bytes);
    }

    static IEnumerable<string> Paths(ItemRecord i)
    {
        if (i.ImagePath is not null) yield return i.ImagePath;
        foreach (var p in i.Images ?? []) yield return p;
        if (i.ImageCopy is not null) yield return i.ImageCopy;
        foreach (var p in i.ImageCopies ?? []) if (p is not null) yield return p;
    }
}
