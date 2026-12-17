namespace Darg.Core.Projects;

public abstract record DocLink
{
    public sealed record Doc(string Path) : DocLink;
    public sealed record Elsewhere(string FullPath) : DocLink;
    public sealed record External(string Target) : DocLink;
    public sealed record Missing(string Reason) : DocLink;
}

public static class DocLinks
{
    public static DocLink Resolve(string link, string? current, IReadOnlyList<string> docs, string folder, IFileStore files)
    {
        link = link.Trim();
        if (link.Length == 0) return new DocLink.Missing("The link is empty.");
        if (link.StartsWith("wiki:", StringComparison.Ordinal)) return Wiki(link[5..], current, docs, folder, files);

        if (link.StartsWith('<') && link.EndsWith('>')) link = link[1..^1].Trim();
        else
        {
            var title = link.IndexOf(" \"", StringComparison.Ordinal);
            if (title > 0 && link.EndsWith('"')) link = link[..title].Trim();
        }

        var scheme = Scheme(link);
        if (scheme is "http" or "https" or "mailto" or "obsidian") return new DocLink.External(link);
        if (scheme == "file")
        {
            try { return Local(new Uri(link).LocalPath, docs, folder, files) ?? new DocLink.Missing($"No file at {new Uri(link).LocalPath}."); }
            catch (UriFormatException) { return new DocLink.Missing($"Can't read the link {link}."); }
        }
        if (scheme is not null && !IsDrive(link)) return new DocLink.External(link);

        var path = link.Split('#')[0];
        if (path.Length == 0) return new DocLink.Missing("That link is to a heading in this doc.");
        try { path = Uri.UnescapeDataString(path); } catch (UriFormatException) { }
        path = path.Replace('\\', '/');

        if (Path.IsPathRooted(path) && IsDrive(path))
            return Local(path, docs, folder, files) ?? new DocLink.Missing($"No file at {path}.");
        if (!OperatingSystem.IsWindows() && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal)
            && (path.StartsWith(Path.GetFullPath(folder).TrimEnd('/') + "/", StringComparison.Ordinal)
                || files.Exists(path) || files.DirectoryExists(path) || files.Exists(path + ".md")))
            return Local(path, docs, folder, files) ?? new DocLink.Missing($"No file at {path}.");

        var baseDir = path.StartsWith('/') ? "" : Dir(current);
        if (IsFull(current) && baseDir.Length > 0)
        {
            var full = Path.GetFullPath(Path.Combine(baseDir, path));
            return Local(full, docs, folder, files) ?? new DocLink.Missing($"No file at {full}.");
        }
        var rel = Normalise(baseDir.Length == 0 ? path.TrimStart('/') : baseDir + "/" + path);
        if (rel is null)
        {
            var full = Path.GetFullPath(Path.Combine(folder, baseDir, path));
            return Local(full, docs, folder, files) ?? new DocLink.Missing($"No file at {full}.");
        }
        return Find(rel, docs, folder, files) ?? new DocLink.Missing($"No doc at {rel}.");
    }

    static DocLink Wiki(string target, string? current, IReadOnlyList<string> docs, string folder, IFileStore files)
    {
        var name = target.Split('#')[0].Split('^')[0].Trim().Replace('\\', '/');
        if (name.Length == 0) return new DocLink.Missing("That link is to a heading in this doc.");
        var dir = Dir(current);

        if (name.Contains('/'))
        {
            foreach (var from in new[] { dir, "" })
                if (Normalise(from.Length == 0 ? name : from + "/" + name) is { } rel && Find(rel, docs, folder, files) is { } hit) return hit;
            var tail = "/" + Strip(name);
            var ends = docs.Where(d => ("/" + Strip(d)).EndsWith(tail, StringComparison.OrdinalIgnoreCase)).ToList();
            if (ends.Count > 0) return new DocLink.Doc(Nearest(ends, dir));
            return InVault(name, current, folder, files) ?? new DocLink.Missing($"No doc called {name} in this folder or its vault.");
        }

        var named = docs.Where(d => Strip(Path.GetFileName(d)).Equals(Strip(name), StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 0) return new DocLink.Doc(Nearest(named, dir));

        if (Path.HasExtension(name) && !IsMarkdown(name) && files.DirectoryExists(folder))
        {
            try
            {
                var file = files.Files(folder, Path.GetFileName(name), recursive: true).FirstOrDefault();
                if (file is not null) return new DocLink.External(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return InVault(name, current, folder, files) ?? new DocLink.Missing($"No doc called {name} in this folder or its vault.");
    }

    static DocLink? InVault(string name, string? current, string folder, IFileStore files)
    {
        if (Vault(folder, files) is not { } vault) return null;
        var file = Path.GetFileName(name);
        var md = IsMarkdown(file) || !LooksLikeFileType(Path.GetExtension(file));
        var pattern = md && !IsMarkdown(file) ? file + ".md" : file;
        List<string> hits;
        try
        {
            hits = files.Files(vault, pattern, recursive: true)
                .Select(f => Path.GetRelativePath(vault, f).Replace('\\', '/'))
                .Where(f => !f.Split('/').Any(part => part.StartsWith('.')))
                .Where(f => !name.Contains('/') || ("/" + Strip(f)).EndsWith("/" + Strip(name.TrimStart('/')), StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (hits.Count == 0) return null;
        var open = current is null ? folder : Path.GetDirectoryName(Path.GetFullPath(Path.Combine(folder, current))) ?? folder;
        var here = Path.GetRelativePath(vault, open).Replace('\\', '/');
        var at = here == "." ? [] : here.Split('/');
        int Shared(string hit) => Dir(hit).Split('/').Zip(at).TakeWhile(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)).Count();
        var best = hits.OrderByDescending(Shared).ThenBy(h => h.Count(c => c == '/')).ThenBy(h => h, StringComparer.OrdinalIgnoreCase).First();
        var hit = Path.GetFullPath(Path.Combine(vault, best));
        return md ? new DocLink.Elsewhere(hit) : new DocLink.External(hit);
    }

    public static string? Vault(string folder, IFileStore files)
    {
        try
        {
            for (var d = Path.GetFullPath(folder); d is not null; d = Path.GetDirectoryName(d))
                if (files.DirectoryExists(Path.Combine(d, ".obsidian"))) return d;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    static bool IsMarkdown(string name) => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

    static bool LooksLikeFileType(string ext) => ext.Length is >= 2 and <= 6 && ext.Skip(1).All(char.IsAsciiLetterOrDigit) && ext.Skip(1).Any(char.IsAsciiLetter);

    static bool IsFull(string? doc) => doc is not null && (IsDrive(doc) || doc.StartsWith("//", StringComparison.Ordinal) || (Path.IsPathRooted(doc) && !OperatingSystem.IsWindows()));

    static DocLink? Find(string rel, IReadOnlyList<string> docs, string folder, IFileStore files)
    {
        var hit = docs.FirstOrDefault(d => d.Equals(rel, StringComparison.OrdinalIgnoreCase))
                  ?? docs.FirstOrDefault(d => d.Equals(rel + ".md", StringComparison.OrdinalIgnoreCase));
        if (hit is not null) return new DocLink.Doc(hit);
        var full = Path.Combine(folder, rel);
        if (files.Exists(full)) return new DocLink.External(Path.GetFullPath(full));
        if (files.DirectoryExists(full)) return new DocLink.External(Path.GetFullPath(full));
        return null;
    }

    static DocLink? Local(string full, IReadOnlyList<string> docs, string folder, IFileStore files)
    {
        full = Path.GetFullPath(full);
        var rel = Path.GetRelativePath(folder, full).Replace('\\', '/');
        if (rel != ".." && !rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(rel) && Find(rel, docs, folder, files) is { } hit) return hit;
        if (IsMarkdown(full) && files.Exists(full)) return new DocLink.Elsewhere(full);
        if (!files.Exists(full) && !files.DirectoryExists(full) && files.Exists(full + ".md")) return new DocLink.Elsewhere(full + ".md");
        return files.Exists(full) || files.DirectoryExists(full) ? new DocLink.External(full) : null;
    }

    static string Nearest(List<string> hits, string dir) =>
        hits.OrderByDescending(h => Dir(h).Equals(dir, StringComparison.OrdinalIgnoreCase))
            .ThenBy(h => h.Count(c => c == '/')).ThenBy(h => h, StringComparer.OrdinalIgnoreCase).First();

    static string Strip(string name) => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;

    static string Dir(string? doc)
    {
        if (string.IsNullOrEmpty(doc)) return "";
        var slash = doc.LastIndexOf('/');
        return slash < 0 ? "" : doc[..slash];
    }

    static string? Normalise(string path)
    {
        var parts = new List<string>();
        foreach (var p in path.Split('/'))
        {
            if (p.Length == 0 || p == ".") continue;
            if (p == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(p);
        }
        return string.Join('/', parts);
    }

    static string? Scheme(string link)
    {
        var colon = link.IndexOf(':');
        if (colon < 1) return null;
        var s = link[..colon];
        return s.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.') && char.IsAsciiLetter(s[0]) ? s.ToLowerInvariant() : null;
    }

    static bool IsDrive(string s) => s.Length >= 3 && char.IsAsciiLetter(s[0]) && s[1] == ':' && s[2] is '/' or '\\';
}
