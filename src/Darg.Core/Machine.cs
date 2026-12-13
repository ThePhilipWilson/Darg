using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Darg.Core.Platform;

/// <summary>The machine that last ran a saved agent (AGE-0006): its stable id (<see cref="Machines.This"/>), its name and
/// its operating system (<c>windows</c>, <c>mac</c> or <c>linux</c>), so the other machine can say where it runs.</summary>
public sealed record MachineMark(string Id, string Name, string Os);

/// <summary>Where an agent runs, as the API says it (AGE-0006: <c>runningOn</c> in agents, agent and needs-you): the other
/// machine as said on screen, when its turn started, and the line the Agents list shows.</summary>
public sealed record RunningOnMark(string Machine, DateTimeOffset Since, string Text)
{
    public JsonObject ToJson() => new() { ["machine"] = Machine, ["since"] = Since.ToString("o", CultureInfo.InvariantCulture), ["text"] = Text };

    /// <summary>A <c>runningOn</c> as the API gave it; null for none or one that doesn't read.</summary>
    public static RunningOnMark? From(JsonNode? node) =>
        node is JsonObject o && (string?)o["machine"] is { } m && (string?)o["text"] is { } t
        && DateTimeOffset.TryParse((string?)o["since"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var since)
            ? new RunningOnMark(m, since, t) : null;

    /// <summary>The mark for a record's machine and turn, seen from <paramref name="here"/>; null when it runs here or nowhere.</summary>
    public static RunningOnMark? Of(MachineMark? m, DateTimeOffset? since, MachineMark here) =>
        Machines.RunningOn(m, since, here) is { } text ? new RunningOnMark(Machines.Label(m!, here), since!.Value, text) : null;
}

/// <summary>This machine as agents' records name it (AGE-0006), and how a record's machine is said on screen.</summary>
public static class Machines
{
    /// <summary>The file in the instance folder holding this machine's id, made the first time it is asked for.</summary>
    public const string FileName = "machine-id";

    static readonly ConcurrentDictionary<string, MachineMark> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>This machine's operating system, as records name it.</summary>
    public static string Os => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "linux";

    /// <summary>This machine: the id kept in <paramref name="instanceFolder"/> (the instance's own folder if not given), made
    /// once and read after that, with its name and operating system.</summary>
    public static MachineMark This(string? instanceFolder = null)
    {
        var folder = Path.GetFullPath(instanceFolder ?? InstanceConfig.Folder());
        return Known.GetOrAdd(folder, f => new MachineMark(IdIn(f), Environment.MachineName, Os));
    }

    static string IdIn(string folder)
    {
        var file = Path.Combine(folder, FileName);
        try
        {
            if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } id) return id;
            Directory.CreateDirectory(folder);
            var made = Guid.NewGuid().ToString("N");
            File.WriteAllText(file, made);
            return made;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "unsaved-" + Environment.MachineName; // the folder can't be written: stable for this name at least
        }
    }

    /// <summary>Whether a record's machine is this one. None (a record from before AGE-0006) counts as this one: it was.</summary>
    public static bool IsThis(MachineMark? m, MachineMark here) => m is null || m.Id == here.Id;

    /// <summary>How a machine is said: "the PC" (Windows), "the Mac", "the Linux machine", with its name added when it runs the
    /// same system as <paramref name="here"/> (two PCs), so the two can be told apart.</summary>
    public static string Label(MachineMark m, MachineMark here)
    {
        var kind = m.Os switch { "windows" => "the PC", "mac" => "the Mac", "linux" => "the Linux machine", _ => "another machine" };
        return m.Os == here.Os && m.Id != here.Id && m.Name.Length > 0 ? $"{kind} ({m.Name})" : kind;
    }

    /// <summary>"Running on the PC since 14:02" while a turn of the agent's runs on another machine; null when it runs here,
    /// or nowhere. A turn started on another day says the day too ("since Thu 14:02").</summary>
    public static string? RunningOn(MachineMark? m, DateTimeOffset? since, MachineMark here)
    {
        if (m is null || IsThis(m, here) || since is not { } at) return null;
        var local = at.ToLocalTime();
        var clock = local.Date == DateTime.Today
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
        return $"Running on {Label(m, here)} since {clock}";
    }
}
