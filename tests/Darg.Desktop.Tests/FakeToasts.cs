using Darg.Desktop;

namespace Darg.Desktop.Tests;

/// <summary>An <see cref="IToasts"/> that shows nothing: each toast goes to a list the test reads, and <see cref="Click"/>
/// plays the person clicking one (WOR-0496).</summary>
public sealed class FakeToasts(List<Notifier.Notification> shown) : IToasts
{
    readonly ToastClicks _clicks = new();

    public int Cleared { get; private set; }

    public event Action<Notifier.Notification>? Opened { add => _clicks.Add(value!); remove => _clicks.Remove(value!); }

    public void Show(string projectId, string agentId, string title, string agentName, string detail, bool needsYou = false, string? cardId = null)
    {
        lock (shown) shown.Add(new Notifier.Notification(projectId, agentId, title, agentName, detail, needsYou, cardId));
    }

    public void Clear() => Cleared++;

    /// <summary>The person clicked this notification.</summary>
    public void Click(Notifier.Notification n) => _clicks.Click(n);
}
