namespace Darg.Desktop;

/// <summary>OS notifications that lead somewhere: each carries the project and agent it is about (and the card, when the
/// agent works one), and clicking it raises <see cref="Opened"/> with them, so the app opens that agent rather than a list,
/// or the card's report or the card once the agent is gone (WOR-0308).
/// Windows: toasts (Action Center), which also reopen the app if it has been closed. Elsewhere: not
/// yet (the tab badge still shows), to do with macOS's UserNotifications.</summary>
public static class Notifier
{
    static readonly object Gate = new();
    static Action<Notification>? _opened;
    static Notification? _pending;

    /// <summary>A notification the person clicked. Raised off the UI thread. A click that came before anything listened
    /// (Windows starts Darg for a toast clicked while it was closed, and says so before the window exists) is kept and
    /// handed to the first handler added, so it isn't lost (WOR-0308).</summary>
    public static event Action<Notification>? Opened
    {
        add
        {
            Notification? pending;
            lock (Gate) { _opened += value; pending = _pending; _pending = null; }
            if (pending is not null) value?.Invoke(pending);
        }
        remove { lock (Gate) _opened -= value; }
    }

    /// <summary>A notification as shown. NeedsYou: it waits on the person's answer, and says so (WOR-0163). CardId: the
    /// card its agent works, so a click still leads somewhere once the agent is forgotten (WOR-0308).</summary>
    public sealed record Notification(string ProjectId, string AgentId, string Title, string AgentName, string Detail, bool NeedsYou = false, string? CardId = null);

    /// <summary>The person clicked this notification: what a toast's activation does, and what a test does in its place.</summary>
    public static void Click(Notification n)
    {
        Action<Notification>? handlers;
        lock (Gate) { handlers = _opened; if (handlers is null) _pending = n; }
        handlers?.Invoke(n);
    }

    /// <summary>A notification a toast's arguments describe, or null when they don't name a project and agent.</summary>
    public static Notification? FromArguments(IReadOnlyDictionary<string, string> args) =>
        args.TryGetValue("project", out var p) && args.TryGetValue("agent", out var a)
            ? new Notification(p, a, "", "", "", CardId: args.TryGetValue("card", out var c) && c.Length > 0 ? c : null)
            : null;

    /// <summary>The small line a toast that waits on the person's answer carries.</summary>
    public const string NeedsYouLine = "Waiting on your decision";

    /// <summary>When set (the integration tests set it), notifications go here instead of to the OS, and
    /// the app's own are never cleared from Action Center.</summary>
    public static Action<Notification>? Capture { get; set; }

    public static void Init()
    {
#if WINDOWS
        Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.OnActivated += e =>
        {
            var args = Microsoft.Toolkit.Uwp.Notifications.ToastArguments.Parse(e.Argument);
            if (FromArguments(args.ToDictionary(kv => kv.Key, kv => kv.Value)) is { } n) Click(n);
        };
#endif
    }

    /// <summary>A toast: "Alpha: has a question" over the agent's name, then the detail; one that waits on
    /// the person's answer (<paramref name="needsYou"/>) carries <see cref="NeedsYouLine"/> beneath.</summary>
    public static void Show(string projectId, string agentId, string title, string agentName, string detail, bool needsYou = false, string? cardId = null)
    {
        if (Capture is { } capture) { capture(new Notification(projectId, agentId, title, agentName, detail, needsYou, cardId)); return; }
#if WINDOWS
        // off the UI thread: a toast takes about 100 ms to show, and five agents finishing together froze the window (WOR-0076)
        Task.Run(() =>
        {
            try
            {
                var toast = new Microsoft.Toolkit.Uwp.Notifications.ToastContentBuilder()
                    .AddArgument("project", projectId)
                    .AddArgument("agent", agentId);
                if (!string.IsNullOrEmpty(cardId)) toast.AddArgument("card", cardId);
                toast
                    .AddText(title)
                    .AddText(agentName)
                    .AddText(detail.Length > 180 ? detail[..180] + "…" : detail);
                if (needsYou) toast.AddAttributionText("● " + NeedsYouLine);
                toast.Show();
            }
            catch (Exception) { /* notifications off or unavailable: the tab badge still shows */ }
        });
#endif
    }

    /// <summary>Clear this app's notifications from Action Center (on exit, so stale ones don't linger).</summary>
    public static void Clear()
    {
        if (Capture is not null) return;
#if WINDOWS
        try { Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.History.Clear(); } catch (Exception) { }
#endif
    }
}
