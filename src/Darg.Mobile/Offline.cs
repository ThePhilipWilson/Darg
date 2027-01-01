using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Darg.Core;
using Darg.Core.Platform;

namespace Darg.Mobile;

public sealed class PhoneData(string folder, IFileStore files)
{
    readonly IFileStore _files = files;

    public string Folder { get; } = folder;

    string SettingsFile => Path.Combine(Folder, "phone-settings.json");

    public AnswerCache Answers { get; } = new(Path.Combine(folder, "answers"), files);

    public static PhoneData Beside(ConnectionStore store) => new(Path.GetDirectoryName(Path.GetFullPath(store.File))!, store.Files);

    public Theme LoadTheme()
    {
        try
        {
            if (!_files.Exists(SettingsFile)) return Themes.Dark;
            using var doc = JsonDocument.Parse(_files.ReadAllText(SettingsFile));
            return Themes.Get(doc.RootElement.TryGetProperty("theme", out var t) ? t.GetString() : null);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return Themes.Dark; }
    }

    public void SaveTheme(Theme theme)
    {
        try { _files.WriteAllText(SettingsFile, JsonSerializer.Serialize(new { theme = theme.Id })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {  }
    }

    string SeenFile => Path.Combine(Folder, "catch-up-seen.txt");

    public string? LoadSeen()
    {
        try { return _files.Exists(SeenFile) ? _files.ReadAllText(SeenFile).Trim() is { Length: > 0 } s ? s : null : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void SaveSeen(DateTime at)
    {
        try { _files.WriteAllText(SeenFile, at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var l = at.ToLocalTime(); var n = now.ToLocalTime();
        return l.Date == n.Date ? l.ToString("HH:mm", CultureInfo.CurrentCulture) : (n - l).TotalDays < 6 ? l.ToString("ddd HH:mm", CultureInfo.CurrentCulture) : l.ToString("d MMM HH:mm", CultureInfo.CurrentCulture);
    }
}

public sealed class AnswerCache(string folder, IFileStore files)
{
    readonly IFileStore _files = files;

    public string Folder { get; } = folder;

    public int MaxFiles { get; init; } = 400;

    static readonly TimeSpan Restamp = TimeSpan.FromMinutes(1);

    readonly Lock _lock = new();
    readonly Dictionary<string, (string Body, DateTimeOffset At)> _written = [];
    int _writes;

    public static readonly IReadOnlySet<string> Reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "projects", "overview", "agents", "agent", "cards", "card", "flows", "notes", "docs", "doc", "reports", "report",
        "boards", "fettle", "fettle-chats", "needs-you",
    };

    static string Key(string address, string command, object? args) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{address.TrimEnd('/')}\n{command.ToLowerInvariant()}\n{JsonSerializer.Serialize(args ?? new { })}")))[..32].ToLowerInvariant();

    string FileFor(string key) => Path.Combine(Folder, key + ".json");

    public (JsonNode? Answer, DateTimeOffset At)? Get(string address, string command, object? args)
    {
        var key = Key(address, command, args);
        try
        {
            lock (_lock)
            {
                var file = FileFor(key);
                if (!_files.Exists(file) || JsonNode.Parse(_files.ReadAllText(file)) is not JsonObject o) return null;
                var at = DateTimeOffset.Parse(o["at"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind);
                var body = o["body"]?.GetValue<string>() ?? "";
                return (Parse(body), at);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or InvalidOperationException or UnauthorizedAccessException or NullReferenceException) { return null; }
    }

    public void Put(string address, string command, object? args, string body)
    {
        var key = Key(address, command, args);
        var now = DateTimeOffset.UtcNow;
        try
        {
            lock (_lock)
            {
                if (_written.TryGetValue(key, out var last) && last.Body == body && now - last.At < Restamp) return;
                _files.WriteAllText(FileFor(key), new JsonObject { ["at"] = now.ToString("o"), ["command"] = command, ["body"] = body }.ToJsonString());
                _written[key] = (body, now);
                if (++_writes % 50 == 1) Prune();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Prune()
    {
        var all = _files.Files(Folder, "*.json");
        if (all.Count <= MaxFiles) return;
        foreach (var f in all.OrderByDescending(f => _files.LastWriteUtc(f)).Skip(MaxFiles))
            try { _files.Delete(f); } catch (IOException) { }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _written.Clear();
            try { if (_files.DirectoryExists(Folder)) _files.DeleteTree(Folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static JsonNode? Parse(string body)
    {
        try { return body.Length == 0 ? null : JsonNode.Parse(body); }
        catch (JsonException) { return JsonValue.Create(body); }
    }
}
