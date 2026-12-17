using Darg.Core;
using Darg.Desktop.Views;

namespace Darg.Desktop;

/// <summary>OS notifications that lead somewhere: each carries the project and agent it is about (and the card, when the
/// agent works one), and clicking it raises <see cref="IToasts.Opened"/> with them, so the app opens that agent rather than
/// a list, or the card's report or the card once the agent is gone (WOR-0308). The thing that shows them is
/// <see cref="IToasts"/>; this holds what a notification is.</summary>
public static class Notifier
{
    /// <summary>A notification as shown. NeedsYou: it waits on the person's answer, and says so (WOR-0163). CardId: the
    /// card its agent works, so a click still leads somewhere once the agent is forgotten (WOR-0308).</summary>
    public sealed record Notification(string ProjectId, string AgentId, string Title, string AgentName, string Detail, bool NeedsYou = false, string? CardId = null);

    /// <summary>A notification a toast's arguments describe, or null when they don't name a project and agent.</summary>
    public static Notification? FromArguments(IReadOnlyDictionary<string, string> args) =>
        args.TryGetValue("project", out var p) && args.TryGetValue("agent", out var a)
            ? new Notification(p, a, "", "", "", CardId: args.TryGetValue("card", out var c) && c.Length > 0 ? c : null)
            : null;

    /// <summary>The small line a toast that waits on the person's answer carries.</summary>
    public const string NeedsYouLine = "Waiting on your decision";
}

/// <summary>What the app asks of the desktop's notifications (WOR-0496): show one, clear them on exit, and hear a click.
/// The one real adapter is <c>Adapters.WindowsToasts</c>; a test uses a fake that records what was shown.</summary>
public interface IToasts
{
    /// <summary>A notification the person clicked. Raised off the UI thread. A click that came before anything listened
    /// (Windows starts Darg for a toast clicked while it was closed, and says so before the window exists) is kept and
    /// handed to the first handler added, so it isn't lost (WOR-0308).</summary>
    event Action<Notifier.Notification>? Opened;

    /// <summary>A toast: "Alpha: has a question" over the agent's name, then the detail; one that waits on
    /// the person's answer (<paramref name="needsYou"/>) carries <see cref="Notifier.NeedsYouLine"/> beneath.</summary>
    void Show(string projectId, string agentId, string title, string agentName, string detail, bool needsYou = false, string? cardId = null);

    /// <summary>Clear this app's notifications from Action Center (on exit, so stale ones don't linger).</summary>
    void Clear();
}

/// <summary>Click delivery shared by every <see cref="IToasts"/>: handlers, and the one click that came before any.</summary>
public sealed class ToastClicks
{
    readonly object _gate = new();
    Action<Notifier.Notification>? _opened;
    Notifier.Notification? _pending;

    public void Add(Action<Notifier.Notification> handler)
    {
        Notifier.Notification? pending;
        lock (_gate) { _opened += handler; pending = _pending; _pending = null; }
        if (pending is not null) handler(pending);
    }

    public void Remove(Action<Notifier.Notification> handler) { lock (_gate) _opened -= handler; }

    /// <summary>The person clicked this notification.</summary>
    public void Click(Notifier.Notification n)
    {
        Action<Notifier.Notification>? handlers;
        lock (_gate) { handlers = _opened; if (handlers is null) _pending = n; }
        handlers?.Invoke(n);
    }
}

/// <summary>The outside systems the desktop app is built on, made once at the root (Program, a test) and handed down.</summary>
public sealed record DesktopSeams(IShellOpen Shell, IProcessStarter Processes, IToasts Toasts, IUiThread Ui, IFileStore Files, IDictationAudio Audio, IEnvironment Environment, IMachineReadings Readings, IHubCli Hub)
{
    /// <summary>The folders whose drives are looked at for a project (null: its working folder and its .darg), worked out on the
    /// pool, never the UI thread. A test gives a slow one (WOR-0339).</summary>
    public Func<ProjectConfig, string[]>? DiskPaths { get; init; }

    /// <summary>The clock the footer's sync line reads (a test moves it on).</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The timers view models tick on (a test fires them by hand).</summary>
    public Darg.Desktop.ViewModels.IUiTimers Timers { get; init; } = Darg.Desktop.ViewModels.UiTimers.Real;

    /// <summary>The instance's folder (DARG_HOME, else the app data folder's Darg/&lt;instance&gt;), read from the environment here
    /// and nowhere else (WOR-0509).</summary>
    public string InstanceFolder => InstanceConfig.Folder(Environment);

    /// <summary>What a test watches or holds in the saved agents' store (WOR-0544); null: nothing.</summary>
    public Darg.Core.Agents.IAgentStoreProbe? StoreProbe { get; init; }

    /// <summary>What picks a card's story board in place of Haiku (<see cref="StoryBoards.Place"/>'s suggest); null: Haiku does (WOR-0544).</summary>
    public Darg.Desktop.ViewModels.IStoryGuess? StoryGuess { get; init; }

    /// <summary>Where the installed copy of Darg is looked for (a test points it into its own folder).</summary>
    public Darg.Core.Boards.InstalledPlaces Installed { get; init; } = Darg.Core.Boards.InstalledPlaces.Machine;

    /// <summary>This instance's agents.log, which every agent's timings write to.</summary>
    public string AgentsLog => Path.Combine(InstanceFolder, "agents.log");

    /// <summary>The person's home folder.</summary>
    public string Home => UserHome.Folder(Environment);

    /// <summary>This machine, as agents' records name it.</summary>
    public MachineMark Machine => Machines.This(Environment, InstanceFolder);
}
