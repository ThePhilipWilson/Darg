using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Platform;

public sealed record PanelState(
    [property: JsonPropertyName("size")] double? Size = null,
    [property: JsonPropertyName("flipped")] bool Flipped = false,
    [property: JsonPropertyName("x")] double? X = null,
    [property: JsonPropertyName("y")] double? Y = null);

public sealed class PanelLayout
{
    public const string FileName = "panel-layout.json";

    public const double MinSize = 120;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly IFileStore _files;
    readonly string _path;
    readonly object _lock = new();
    Dictionary<string, PanelState> _panels;

    public PanelLayout(IFileStore files, string instanceFolder)
    {
        _files = files;
        _path = FilePath(instanceFolder);
        _panels = Read(files, _path);
    }

    public static string FilePath(string instanceFolder) => Path.Combine(instanceFolder, FileName);

    static Dictionary<string, PanelState> Read(IFileStore files, string path)
    {
        try
        {
            if (!files.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            var read = JsonSerializer.Deserialize<Dictionary<string, PanelState>>(files.ReadAllText(path), Json);
            return read is null ? new(StringComparer.OrdinalIgnoreCase) : new(read.Where(p => p.Value is not null), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    public PanelState Get(string key)
    {
        lock (_lock) return _panels.TryGetValue(key, out var s) ? s : new PanelState();
    }

    public const string BarPrefix = "bar-";
    public const double MinBar = 24, MaxBar = 240;

    public static double? Sane(double? size) => size is { } v && double.IsFinite(v) && v >= MinSize && v <= 4000 ? v : null;

    public static double? Sane(string key, double? size) =>
        key.StartsWith(BarPrefix, StringComparison.OrdinalIgnoreCase)
            ? size is { } v && double.IsFinite(v) && v >= MinBar && v <= MaxBar ? v : null
            : Sane(size);

    public void Set(string key, PanelState state)
    {
        lock (_lock)
        {
            if (_panels.TryGetValue(key, out var old) && old == state) return;
            _panels[key] = state with { Size = Sane(key, state.Size) };
        }
    }

    public bool Save()
    {
        string text;
        lock (_lock) text = JsonSerializer.Serialize(_panels, Json);
        try
        {
            _files.CreateDirectory(Path.GetDirectoryName(_path)!);
            _files.WriteAllText(_path, text);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public bool Reset()
    {
        lock (_lock) _panels.Clear();
        return Save();
    }
}
