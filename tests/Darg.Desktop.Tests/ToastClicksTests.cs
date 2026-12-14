using Avalonia.Headless.XUnit;
using Darg.Core;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>The toasts' click delivery, run on the fake and on <see cref="ToastClicks"/> the real adapter is built on (the
/// Windows toast API itself is the one thing no test starts), and a window test that nothing reaches the OS (WOR-0496).</summary>
public class ToastClicksTests
{
    static Notifier.Notification Note(string agent = "a") => new("proj", agent, "t", "Proj", "d");

    /// <summary>The fake's click delivery, and the one the real adapter uses: both must behave alike.</summary>
    static (Action<Action<Notifier.Notification>> add, Action<Notifier.Notification> click) Make(bool fake)
    {
        if (fake) { var toasts = new FakeToasts([]); return (h => toasts.Opened += h, toasts.Click); }
        var clicks = new ToastClicks();
        return (clicks.Add, clicks.Click);
    }
    [Theory, InlineData(true), InlineData(false)]
    public void A_click_reaches_the_handler(bool fake)
    {
        var (add, click) = Make(fake);
        var got = new List<string>();
        add(n => got.Add(n.AgentId));
        click(Note("x"));
        Assert.Equal(["x"], got);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_click_before_anything_listens_is_kept_for_the_first_handler_only(bool fake)
    {
        var (add, click) = Make(fake);
        click(Note("early"));
        var first = new List<string>(); var second = new List<string>();
        add(n => first.Add(n.AgentId));
        add(n => second.Add(n.AgentId));
        Assert.Equal(["early"], first);
        Assert.Empty(second);
    }

    [AvaloniaFact]
    public async Task The_app_shows_toasts_and_opens_links_on_the_fakes_it_was_given()
    {
        using var app = DargApp.Make();
        var card = app.Card("tidy the footer", "To Do");
        await app.Start();
        Assert.Same(app.Shell, app.Main.Shell);
        Assert.Same(app.Shell, app.Project.Shell);
        await app.Api("work-on", new { project = "proj", card = card.Id });
        // the open and start of the real OS were never reached: the fakes hold what was asked
        Assert.Empty(app.Shell.Opened);
        Assert.Empty(app.Processes.Launched);
    }
}
