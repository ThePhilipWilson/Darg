using Darg.Core;
using Darg.Desktop.Views;

namespace Darg.Desktop;

public static class Notifier
{
    public sealed record Notification(string ProjectId, string AgentId, string Title, string AgentName, string Detail, bool NeedsYou = false, string? CardId = null);

    public static Notification? FromArguments(IReadOnlyDictionary<string, string> args) =>
        args.TryGetValue("project", out var p) && args.TryGetValue("agent", out var a)
            ? new Notification(p, a, "", "", "", CardId: args.TryGetValue("card", out var c) && c.Length > 0 ? c : null)
            : null;

    public const string NeedsYouLine = "Waiting on your decision";
}

public interface IToasts
{
    event Action<Notifier.Notification>? Opened;

    void Show(string projectId, string agentId, string title, string agentName, string detail, bool needsYou = false, string? cardId = null);

    void Clear();
}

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

    public void Click(Notifier.Notification n)
    {
        Action<Notifier.Notification>? handlers;
        lock (_gate) { handlers = _opened; if (handlers is null) _pending = n; }
        handlers?.Invoke(n);
    }
}

public sealed record DesktopSeams(IShellOpen Shell, IProcessStarter Processes, IToasts Toasts, IUiThread Ui, IFileStore Files, IDictationAudio Audio, IEnvironment Environment, IMachineReadings Readings, IHubCli Hub)
{
    public Func<ProjectConfig, string[]>? DiskPaths { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    public IToolNetwork Network { get; init; } = Darg.Core.Projects.Adapters.ToolSeams.Network;

    public Darg.Desktop.ViewModels.IUiTimers Timers { get; init; } = Darg.Desktop.ViewModels.UiTimers.Real;

    public string InstanceFolder => InstanceConfig.Folder(Environment, Files);

    public Darg.Core.Agents.IAgentStoreProbe? StoreProbe { get; init; }

    public Darg.Desktop.ViewModels.IStoryGuess? StoryGuess { get; init; }

    Darg.Core.Boards.InstalledPlaces? _installed;

    public Darg.Core.Boards.InstalledPlaces Installed { get => _installed ??= Darg.Core.Boards.InstalledPlaces.Machine(Files, Environment); init => _installed = value; }

    public string AgentsLog => Path.Combine(InstanceFolder, "agents.log");

    Darg.Core.Agents.StallLimits? _stalls;

    public Darg.Core.Agents.StallLimits Stalls => _stalls ??= new Darg.Core.Agents.StallLimits(Files, AgentsLog, Clock);

    public string Home => UserHome.Folder(Environment);

    public MachineMark Machine => Machines.This(Environment, InstanceFolder, Files);
}
