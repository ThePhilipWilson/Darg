using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Darg.Core.Platform;

public sealed record MachineMark(string Id, string Name, string Os);

public sealed record RunningOnMark(string Machine, DateTimeOffset Since, string Text)
{
    public JsonObject ToJson() => new() { ["machine"] = Machine, ["since"] = Since.ToString("o", CultureInfo.InvariantCulture), ["text"] = Text };

    public static RunningOnMark? From(JsonNode? node) =>
        node is JsonObject o && (string?)o["machine"] is { } m && (string?)o["text"] is { } t
        && DateTimeOffset.TryParse((string?)o["since"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var since)
            ? new RunningOnMark(m, since, t) : null;

    public static RunningOnMark? Of(MachineMark? m, DateTimeOffset? since, MachineMark here, TimeProvider? time = null) =>
        Machines.RunningOn(m, since, here, time) is { } text ? new RunningOnMark(Machines.Label(m!, here), since!.Value, text) : null;
}

public static class Machines
{
    public const string FileName = "machine-id";

    static readonly ConcurrentDictionary<string, MachineMark> Known = new(StringComparer.OrdinalIgnoreCase);

    public static string Os => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux";

    public static MachineMark This(IEnvironment env, string instanceFolder, IFileStore files)
    {
        var folder = Path.GetFullPath(instanceFolder);
        return Known.GetOrAdd(folder, f => new MachineMark(IdIn(f, env.MachineName, files), env.MachineName, Os));
    }

    static string IdIn(string folder, string machineName, IFileStore files)
    {
        var file = Path.Combine(folder, FileName);
        try
        {
            if (files.Exists(file) && files.ReadAllText(file).Trim() is { Length: > 0 } id) return id;
            files.CreateDirectory(folder);
            var made = Guid.NewGuid().ToString("N");
            files.WriteAllText(file, made);
            return made;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "unsaved-" + machineName;
        }
    }

    public static bool IsThis(MachineMark? m, MachineMark here) => m is null || m.Id == here.Id;

    public static string Label(MachineMark m, MachineMark here)
    {
        var kind = m.Os switch { "windows" => "the PC", "mac" => "the Mac", "linux" => "the Linux machine", _ => "another machine" };
        return m.Os == here.Os && m.Id != here.Id && m.Name.Length > 0 ? $"{kind} ({m.Name})" : kind;
    }

    public static string? RunningOn(MachineMark? m, DateTimeOffset? since, MachineMark here, TimeProvider? time = null)
    {
        if (m is null || IsThis(m, here) || since is not { } at) return null;
        var local = at.ToLocalTime();
        var clock = local.Date == (time ?? TimeProvider.System).GetLocalNow().Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
        return $"Running on {Label(m, here)} since {clock}";
    }
}
