namespace Darg.Desktop.Adapters;

public sealed class WindowsToasts : IToasts
{
    readonly ToastClicks _clicks = new();

    public WindowsToasts()
    {
#if WINDOWS
        Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.OnActivated += e =>
        {
            var args = Microsoft.Toolkit.Uwp.Notifications.ToastArguments.Parse(e.Argument);
            if (Notifier.FromArguments(args.ToDictionary(kv => kv.Key, kv => kv.Value)) is { } n) _clicks.Click(n);
        };
#endif
    }

    public event Action<Notifier.Notification>? Opened { add => _clicks.Add(value!); remove => _clicks.Remove(value!); }

    public void Show(string projectId, string agentId, string title, string agentName, string detail, bool needsYou = false, string? cardId = null)
    {
#if WINDOWS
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
                    .AddText(detail.Length > 120 ? detail[..120] + "…" : detail);
                if (needsYou) toast.AddAttributionText("● " + Notifier.NeedsYouLine);
                toast.Show();
            }
            catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"WindowsToasts: {swallowed.Message}");  }
        });
#endif
    }

    public void Clear()
    {
#if WINDOWS
        try { Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.History.Clear(); } catch (Exception swallowed) { System.Diagnostics.Trace.WriteLine($"WindowsToasts: {swallowed.Message}"); }
#endif
    }
}
