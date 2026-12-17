using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Mobile;

public sealed class PhoneData(string folder)
{
    public string Folder { get; } = folder;

    string SettingsFile => Path.Combine(Folder, "phone-settings.json");

    public AnswerCache Answers { get; } = new(Path.Combine(folder, "answers"));

    public static PhoneData Beside(ConnectionStore store) => new(Path.GetDirectoryName(Path.GetFullPath(store.File))!);

    public Theme LoadTheme()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return Themes.Dark;
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            return Themes.Get(doc.RootElement.TryGetProperty("theme", out var t) ? t.GetString() : null);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return Themes.Dark; }
    }

    public void SaveTheme(Theme theme)
    {
        try { Directory.CreateDirectory(Folder); File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new { theme = theme.Id })); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {  }
    }

    public static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var l = at.ToLocalTime(); var n = now.ToLocalTime();
        return l.Date == n.Date ? l.ToString("HH:mm", CultureInfo.CurrentCulture) : (n - l).TotalDays < 6 ? l.ToString("ddd HH:mm", CultureInfo.CurrentCulture) : l.ToString("d MMM HH:mm", CultureInfo.CurrentCulture);
    }
}

public sealed class AnswerCache(string folder)
{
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
                if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject o) return null;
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
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FileFor(key), new JsonObject { ["at"] = now.ToString("o"), ["command"] = command, ["body"] = body }.ToJsonString());
                _written[key] = (body, now);
                if (++_writes % 50 == 1) Prune();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Prune()
    {
        var files = new DirectoryInfo(Folder).GetFiles("*.json");
        if (files.Length <= MaxFiles) return;
        foreach (var f in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxFiles))
            try { f.Delete(); } catch (IOException) { }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _written.Clear();
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static JsonNode? Parse(string body)
    {
        try { return body.Length == 0 ? null : JsonNode.Parse(body); }
        catch (JsonException) { return JsonValue.Create(body); }
    }
}
