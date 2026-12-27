using Darg.Core;

namespace Darg.Core.Tests;

public sealed class MemoryFileStore : IFileStore
{
    readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _created = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _written = new(StringComparer.OrdinalIgnoreCase);
    long _tick;
    readonly Dictionary<string, byte[]> _bytes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _modified = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);

    static string Key(string p) => p.Replace('/', '\\').TrimEnd('\\');
    static string? Parent(string p) => Path.GetDirectoryName(p)?.Replace('/', '\\').TrimEnd('\\');

    public MemoryFileStore With(string file, string text) { WriteAllText(file, text); return this; }
    public IEnumerable<string> Paths => _files.Keys;
    public string? Text(string file) => _files.GetValueOrDefault(Key(file));

    public bool Exists(string file) => _files.ContainsKey(Key(file));

    public bool DirectoryExists(string folder)
    {
        var k = Key(folder);
        return _folders.Contains(k) || _files.Keys.Any(f => f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public string ReadAllText(string file) =>
        _files.TryGetValue(Key(file), out var t) ? t : throw new FileNotFoundException(file);

    public string[] ReadAllLines(string file)
    {
        var text = ReadAllText(file).ReplaceLineEndings("\n");
        return text.Length == 0 ? [] : text.EndsWith('\n') ? text[..^1].Split('\n') : text.Split('\n');
    }

    public void WriteAllText(string file, string text)
    {
        var k = Key(file);
        MakeFolders(Parent(k));
        if (!_files.ContainsKey(k)) _created[k] = DateTime.UtcNow;
        _files[k] = text;
        _bytes.Remove(k);
        _modified[k] = DateTime.Now;
        _written[k] = ++_tick;
    }

    public void AppendAllText(string file, string text) => WriteAllText(file, (_files.GetValueOrDefault(Key(file)) ?? "") + text);

    public byte[] ReadAllBytes(string file) =>
        _bytes.TryGetValue(Key(file), out var b) ? b : System.Text.Encoding.UTF8.GetBytes(ReadAllText(file));

    public void WriteAllBytes(string file, byte[] bytes)
    {
        WriteAllText(file, System.Text.Encoding.Latin1.GetString(bytes));
        _bytes[Key(file)] = bytes;
    }

    public DateTime LastWriteTime(string file) =>
        _modified.TryGetValue(Key(file), out var t) ? t : throw new FileNotFoundException(file);

    public void WriteAllLines(string file, IEnumerable<string> lines) =>
        WriteAllText(file, string.Concat(lines.Select(l => l + Environment.NewLine)));

    public bool TryCreateNew(string file, string text)
    {
        if (Exists(file)) return false;
        WriteAllText(file, text);
        return true;
    }

    public string ReadAllTextShared(string file) => ReadAllText(file);
    public void CreateDirectory(string folder) => MakeFolders(Key(folder));

    void MakeFolders(string? folder)
    {
        for (; !string.IsNullOrEmpty(folder); folder = Parent(folder))
            if (_folders.Add(folder)) _created[folder] = DateTime.UtcNow;
    }

    public IReadOnlyList<string> Files(string folder, string pattern = "*", bool recursive = false)
    {
        var k = Key(folder);
        return _files.Keys
            .Where(f => recursive ? f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase) : string.Equals(Parent(f), k, StringComparison.OrdinalIgnoreCase))
            .Where(f => Matches(Path.GetFileName(f), pattern))
            .ToList();
    }

    public IReadOnlyList<string> Folders(string folder)
    {
        var k = Key(folder);
        return _folders.Concat(_files.Keys.SelectMany(Ancestors))
            .Where(d => string.Equals(Parent(d), k, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static IEnumerable<string> Ancestors(string file)
    {
        for (var d = Parent(file); !string.IsNullOrEmpty(d); d = Parent(d)) yield return d;
    }

    static bool Matches(string name, string pattern) =>
        pattern == "*" || System.Text.RegularExpressions.Regex.IsMatch(name, "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public void DeleteFolder(string folder)
    {
        if (!IsEmpty(folder)) throw new IOException($"{folder} isn't empty");
        _folders.Remove(Key(folder));
    }

    public void DeleteTree(string folder)
    {
        var k = Key(folder);
        if (!DirectoryExists(folder)) throw new DirectoryNotFoundException(folder);
        foreach (var f in _files.Keys.Where(f => f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)).ToList()) Delete(f);
        _folders.RemoveWhere(d => string.Equals(d, k, StringComparison.OrdinalIgnoreCase) || d.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public bool IsEmpty(string folder) => Files(folder).Count == 0 && Folders(folder).Count == 0;

    public void Delete(string file) { _files.Remove(Key(file)); _created.Remove(Key(file)); _bytes.Remove(Key(file)); _modified.Remove(Key(file)); }

    public void Move(string from, string to, bool overwrite)
    {
        var text = ReadAllText(from);
        if (Exists(to) && !overwrite) throw new IOException($"{to} exists");
        var made = _created.GetValueOrDefault(Key(from));
        Delete(from);
        WriteAllText(to, text);
        _created[Key(to)] = made;
    }

    public void MoveFolder(string from, string to)
    {
        var (a, b) = (Key(from), Key(to));
        if (!DirectoryExists(a)) throw new DirectoryNotFoundException(from);
        if (DirectoryExists(b) || Exists(b)) throw new IOException($"{to} exists");
        string Re(string k) => b + k[a.Length..];
        bool Under(string k) => string.Equals(k, a, StringComparison.OrdinalIgnoreCase) || k.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase);
        MakeFolders(Parent(b));
        foreach (var k in _files.Keys.Where(Under).ToList())
        {
            _files[Re(k)] = _files[k]; _files.Remove(k);
            if (_bytes.Remove(k, out var bytes)) _bytes[Re(k)] = bytes;
            if (_created.Remove(k, out var c)) _created[Re(k)] = c;
            if (_modified.Remove(k, out var m)) _modified[Re(k)] = m;
        }
        foreach (var d in _folders.Where(Under).ToList())
        {
            _folders.Remove(d);
            _folders.Add(Re(d));
            if (_created.Remove(d, out var c)) _created[Re(d)] = c;
        }
        _folders.Add(b);
    }

    public void Copy(string from, string to)
    {
        if (Exists(to)) throw new IOException($"{to} exists");
        WriteAllText(to, ReadAllText(from));
    }

    public void Copy(string from, string to, bool overwrite)
    {
        if (!overwrite && Exists(to)) throw new IOException($"{to} exists");
        WriteAllText(to, ReadAllText(from));
    }

    readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);

    public IDisposable? TryLock(string file)
    {
        var k = Key(file);
        if (!_locked.Add(k)) return null;
        WriteAllText(file, "");
        return new Release(() => { _locked.Remove(k); _files.Remove(k); });
    }

    public bool IsHeld(string file) => _locked.Contains(Key(file));

    sealed class Release(Action done) : IDisposable { public void Dispose() => done(); }

    public byte[] ReadRange(string file, long offset, int count)
    {
        var all = ReadAllBytes(file);
        return offset >= all.Length ? [] : all[(int)offset..(int)Math.Min(all.Length, offset + count)];
    }

    public void AppendBytes(string file, byte[] bytes) =>
        WriteAllBytes(file, [.. (Exists(file) ? ReadAllBytes(file) : []), .. bytes]);

    public (long Length, long WriteTicks) Stamp(string file) =>
        _files.TryGetValue(Key(file), out var t) ? (t.Length, _written[Key(file)]) : throw new FileNotFoundException(file);

    public DateTime LastWriteUtc(string path) =>
        _modified.TryGetValue(Key(path), out var t) ? t.ToUniversalTime() : FolderWriteUtc(path);

    public DateTime FolderWriteUtc(string folder) =>
        DirectoryExists(folder) ? _created.GetValueOrDefault(Key(folder), DateTime.UtcNow) : DateTime.MinValue;

    public DateTime LatestWriteUtc(string folder)
    {
        if (!DirectoryExists(folder)) return DateTime.MinValue;
        var k = Key(folder);
        var last = FolderWriteUtc(folder);
        foreach (var f in _files.Keys.Where(f => f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)))
            if (_modified.TryGetValue(f, out var m) && m.ToUniversalTime() > last) last = m.ToUniversalTime();
        return last;
    }

    public bool TryRenameFolder(string from, string to)
    {
        var f = Key(from);
        var t = Key(to);
        if (!DirectoryExists(from) || DirectoryExists(to) || _locked.Any(l => l.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))) return false;
        string Re(string path) => t + path[f.Length..];
        foreach (var file in _files.Keys.Where(x => x.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var n = Re(file);
            _files[n] = _files[file]; _files.Remove(file);
            if (_bytes.Remove(file, out var b)) _bytes[n] = b;
            if (_modified.Remove(file, out var m)) _modified[n] = m;
            if (_created.Remove(file, out var c)) _created[n] = c;
            if (_written.Remove(file, out var wr)) _written[n] = wr;
        }
        foreach (var d in _folders.Where(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase) || x.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _folders.Remove(d);
            _folders.Add(Re(d));
        }
        MakeFolders(Parent(t));
        _folders.Add(t);
        return true;
    }

    readonly HashSet<string> _links = new(StringComparer.OrdinalIgnoreCase);

    public bool IsLink(string folder) => _links.Contains(Key(folder));

    public bool TryLink(string link, string target)
    {
        if (DirectoryExists(link) || _files.ContainsKey(Key(link))) return false;
        _folders.Add(Key(link));
        _links.Add(Key(link));
        return true;
    }

    public bool ForceDeleteTree(string folder)
    {
        if (DirectoryExists(folder)) DeleteTree(folder);
        return true;
    }

    public long TreeBytes(string folder)
    {
        var k = Key(folder);
        return _files.Keys.Where(f => f.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)).Sum(f => (long)ReadAllBytes(f).Length);
    }

    public DateTime CreatedUtc(string file) =>
        _created.TryGetValue(Key(file), out var t) ? t : throw new FileNotFoundException(file);
}
