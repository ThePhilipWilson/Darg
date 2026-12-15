using System.Globalization;
namespace Darg.Core.Agents;

/// <summary>A project's cap on agents at work at once (WOR-0245, <see cref="ProjectConfig.MaxAgents"/>). A new agent of the
/// project (a card's work, rework, QA or Improve agent, a queue's next card, a flow's stage, a chat, a planner) starts only
/// while fewer than the cap are at work and none is already waiting; otherwise it is pending, and the pending ones start in
/// the order they were asked for as agents stop. At work means starting or mid-turn: one waiting on the person (a question,
/// a permission) or done with its turn isn't, as on the rail's count. Only starting a new agent is held: a message to one
/// already started, the person's or Darg's (carry on after a usage reset or a cut-off turn), goes at once.
/// <para>Beside it, the instance's cap (WOR-0332, <see cref="InstanceMax"/>, <c>maxAgentsAtWork</c> in <c>synced/settings.json</c>,
/// default 15, 0 none): memory, the thread pool and the UI thread are shared by every project's agents, so a new agent of any
/// project also waits while that many are at work across the instance, and the waiting ones of every project start first
/// asked first as any stops (docs/agent-cost.md, How many at once).</para></summary>
public static class AgentCap
{
    /// <summary>The cap, or null for none (unset, 0 or less).</summary>
    public static int? Of(int? max) => max is > 0 ? max : null;

    /// <summary>Whether a new agent waits: there is a cap, and it is reached or others are already waiting (first asked,
    /// first started).</summary>
    public static bool MustWait(int? max, int running, int pending) => Of(max) is { } cap && (pending > 0 || running >= cap);

    /// <summary>How many pending agents may start now.</summary>
    public static int Free(int? max, int running) => Of(max) is { } cap ? Math.Max(0, cap - running) : int.MaxValue;

    /// <summary>A pending agent's state, as the list and its card's tile show it ("waiting to start · 2nd in line").</summary>
    public static string State(int place) => place > 0 ? $"waiting to start · {Ordinal(place)} in line" : "waiting to start";

    /// <summary>Why it waits, its activity line: the cap and how many are at work.</summary>
    public static string Why(int? max, int running) => Of(max) is { } cap
        ? $"Waiting: {running} of this project's agents {(running == 1 ? "is" : "are")} at work, and its most at once is {cap} (Setup). Starts by itself when one stops."
        : "Waiting to start.";

    /// <summary>The setting as Setup's box shows it: empty for no cap.</summary>
    public static string Render(int? max) => Of(max)?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>Setup's box read back: a whole number over 0, else no cap (empty, 0, words).</summary>
    public static int? Parse(string? text) => int.TryParse(text?.Trim(), out var n) && n > 0 ? n : null;

    // ---- The instance's cap (WOR-0332)

    /// <summary>The instance cap's default: what WOR-0315 measured the machine to carry once agents' pipes stopped holding
    /// pool threads (WOR-0331).</summary>
    public const int InstanceDefault = 15;

    static int? _instance;

    /// <summary>The most agents at work at once across every project; 0 means no limit.</summary>
    public static int InstanceMax
    {
        get => _instance ?? InstanceDefault; // the app loads the setting as it starts (LoadInstance)
        set => _instance = Math.Max(0, value);
    }

    /// <summary>Take the setting from <c>settings.json</c> (the app at start).</summary>
    public static void LoadInstance(string instanceFolder) => LoadInstance(AppSettings.Load(instanceFolder));

    /// <summary>Take the setting from settings already read (a synced change).</summary>
    public static void LoadInstance(AppSettings settings) => _instance = Math.Max(0, settings.MaxAgentsAtWork);

    /// <summary>Set it and save it to settings.json; null when saved, else why not (it holds for this run all the same).</summary>
    public static string? SetInstance(int max, string instanceFolder)
    {
        max = Math.Max(0, max);
        InstanceMax = max;
        var settings = AppSettings.Load(instanceFolder);
        if (settings.MaxAgentsAtWork == max) return null;
        settings.MaxAgentsAtWork = max;
        return settings.Save(instanceFolder);
    }

    /// <summary>Whether the instance's cap is reached with this many at work across every project.</summary>
    public static bool InstanceFull(int running) => Of(InstanceMax) is { } cap && running >= cap;

    /// <summary>Why an agent the instance's cap holds waits, its activity line.</summary>
    public static string WhyInstance(int running) =>
        $"Waiting: {running} {(running == 1 ? "agent is" : "agents are")} at work across every project, and the instance's most at once is {InstanceMax} (Settings). Starts by itself when one stops.";

    /// <summary>Settings' words for the instance cap.</summary>
    public static string InstanceWords(int max) => max <= 0
        ? "No limit: agents of every project start however many are at work (a project's own cap in Setup still holds)."
        : $"Past {max} {(max == 1 ? "agent" : "agents")} at work across every project, a new one waits to start and starts by itself as one stops. " +
          "A project's own cap in Setup holds as well; messages to agents already started are never held.";

    public static string Ordinal(int n) => (n % 100) is 11 or 12 or 13 ? $"{n}th" : (n % 10) switch
    {
        1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th",
    };
}
