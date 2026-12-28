using System.Text.Json;
using System.Text.RegularExpressions;
using Darg.Core.Platform;
using Darg.Core.Platform.Adapters;

namespace Darg.Mobile;

public sealed record Connection(string Address, string Token, string Fingerprint = "", string Name = "")
{
    public const string DefaultAddress = "http://localhost:47817";

    public bool IsComplete => Address.Length > 0 && Token.Length > 0;

    public bool IsPinned => Fingerprint.Length > 0;

    public string ApiBase => IsPinned ? $"{Address}/api" : $"{Address}/api/{Uri.EscapeDataString(Token)}";

    public string Route => IsPinned
        ? $"Paired with {(Name.Length > 0 ? Name : Address)} · certificate pinned ({Fingerprint[..8]}…) · {Address}"
        : $"USB route · {Address}";

    public static (string Address, string? Token)? ParseAddress(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!Regex.IsMatch(text, "^[a-zA-Z][a-zA-Z0-9+.-]*://")) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            return null;
        var port = uri.IsDefaultPort && !Regex.IsMatch(text, @"://[^/]+:\d+") ? 47817 : uri.Port;
        var address = $"{uri.Scheme}://{(uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.DnsSafeHost}]" : uri.Host)}:{port}";
        var m = Regex.Match(uri.AbsolutePath, "^/api/([^/]+)");
        return (address, m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null);
    }
}

public sealed class ConnectionStore(string file, IFileStore? files = null)
{
    readonly IFileStore _files = files ?? DiskFileStore.Instance;

    public string File { get; } = file;

    public IFileStore Files => _files;

    public static ConnectionStore Default() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "connection.json"));

    public Connection? Load()
    {
        try
        {
            if (!_files.Exists(File)) return null;
            using var doc = JsonDocument.Parse(_files.ReadAllText(File));
            var address = doc.RootElement.TryGetProperty("address", out var a) ? a.GetString() ?? "" : "";
            var token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() ?? "" : "";
            var fp = doc.RootElement.TryGetProperty("fingerprint", out var f) ? f.GetString() ?? "" : "";
            var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            return new Connection(address.TrimEnd('/'), token.Trim(), fp.Trim().ToLowerInvariant(), name);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(Connection c)
    {
        _files.WriteAllText(File, JsonSerializer.Serialize(new { address = c.Address, token = c.Token, fingerprint = c.Fingerprint, name = c.Name }));
    }

    public void Clear()
    {
        try { _files.Delete(File); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
