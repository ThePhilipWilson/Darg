using System.Globalization;
namespace Darg.Core.Agents;

public static class AgentCap
{
    public static int? Of(int? max) => max is > 0 ? max : null;

    public static bool MustWait(int? max, int running, int pending) => Of(max) is { } cap && (pending > 0 || running >= cap);

    public static int Free(int? max, int running) => Of(max) is { } cap ? Math.Max(0, cap - running) : int.MaxValue;

    public static string State(int place) => place > 0 ? $"waiting to start · {Ordinal(place)} in line" : "waiting to start";

    public static string Why(int? max, int running) => Of(max) is { } cap
        ? $"Waiting: {running} of this project's agents {(running == 1 ? "is" : "are")} at work, and its most at once is {cap} (Setup). Starts by itself when one stops."
        : "Waiting to start.";

    public static string Render(int? max) => Of(max)?.ToString(CultureInfo.InvariantCulture) ?? "";

    public static int? Parse(string? text) => int.TryParse(text?.Trim(), out var n) && n > 0 ? n : null;


    public const int InstanceDefault = 15;

    static int? _instance;

    public static int InstanceMax
    {
        get => _instance ?? InstanceDefault;
        set => _instance = Math.Max(0, value);
    }

    public static void LoadInstance(string instanceFolder, IFileStore files) => LoadInstance(AppSettings.Load(instanceFolder, files));

    public static void LoadInstance(AppSettings settings) => _instance = Math.Max(0, settings.MaxAgentsAtWork);

    public static string? SetInstance(int max, string instanceFolder, IFileStore files)
    {
        max = Math.Max(0, max);
        InstanceMax = max;
        var settings = AppSettings.Load(instanceFolder, files);
        if (settings.MaxAgentsAtWork == max) return null;
        settings.MaxAgentsAtWork = max;
        return settings.Save(instanceFolder, files);
    }

    public static bool InstanceFull(int running) => Of(InstanceMax) is { } cap && running >= cap;

    public static string WhyInstance(int running) =>
        $"Waiting: {running} {(running == 1 ? "agent is" : "agents are")} at work across every project, and the instance's most at once is {InstanceMax} (Settings). Starts by itself when one stops.";

    public static string InstanceWords(int max) => max <= 0
        ? "No limit: agents of every project start however many are at work (a project's own cap in Setup still holds)."
        : $"Past {max} {(max == 1 ? "agent" : "agents")} at work across every project, a new one waits to start and starts by itself as one stops. " +
          "A project's own cap in Setup holds as well; messages to agents already started are never held.";

    public static string Ordinal(int n) => (n % 100) is 11 or 12 or 13 ? $"{n}th" : (n % 10) switch
    {
        1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th",
    };
}
