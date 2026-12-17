using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

public class UserJumpsTests
{
    [AvaloniaFact]
    public async Task Next_and_previous_jump_between_the_persons_messages_and_stop_at_the_ends()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        await app.Api("start-agent", new { project = "proj", prompt = "hello" });
        var agent = Assert.Single(app.Agents.Agents);
        await app.Until(() => agent.IsDone, "the first turn to end");

        agent.Items.Clear();
        var users = new List<UserItem>();
        for (var turn = 0; turn < 12; turn++)
        {
            var u = new UserItem($"message {turn} from the person", DiskFileStore.Instance);
            users.Add(u);
            agent.Items.Add(u);
            for (var k = 0; k < 25; k++)
                agent.Items.Add(new NoteItem(k % 5 == 0 ? string.Join("\n", Enumerable.Range(0, 8).Select(l => $"reply {turn}.{k} line {l}")) : $"reply {turn}.{k}", false));
        }
        await app.Api("show", new { project = "proj", agent = agent.Id });
        await DargApp.Settle(200);

        var list = app.Window.GetVisualDescendants().OfType<ItemsControl>().First(c => AutomationProperties.GetName(c) == "Transcript");
        var sv = list.GetVisualAncestors().OfType<ScrollViewer>().First();
        var view = list.GetVisualAncestors().OfType<AgentsView>().First();
        Button Find(string name) => app.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == name);
        var prev = Find("PrevUser");
        var next = Find("NextUser");
        await app.Until(() => sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 2, "the chat to open at its newest entry");

        await app.Until(() => prev.IsEffectivelyVisible && prev.IsEnabled && !next.IsEnabled, "previous on, next off at the end");
        app.Shot("user-jumps-at-end");

        for (var turn = users.Count - 1; turn >= 0; turn--)
        {
            prev.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var index = agent.Items.IndexOf(users[turn]);
            await app.Until(() => AtTop(list, sv, index), $"previous to land on message {turn}");
        }
        app.Shot("user-jumps-first");

        await app.Until(() => !prev.IsEnabled && next.IsEnabled, "previous off at the first message");
        var before = sv.Offset.Y;
        prev.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DargApp.Settle(150);
        Assert.Equal(before, sv.Offset.Y, 1);

        for (var turn = 1; turn < users.Count; turn++)
        {
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.Alt, Source = view });
            var index = agent.Items.IndexOf(users[turn]);
            await app.Until(() => Shows(list, sv, index), $"next to reach message {turn}");
        }

        view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up, KeyModifiers = KeyModifiers.Alt, Source = view });
        var tenth = agent.Items.IndexOf(users[^2]);
        await app.Until(() => AtTop(list, sv, tenth), "Alt+Up to land on the one before the last");

        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await app.Until(() => Shows(list, sv, agent.Items.IndexOf(users[^1])), "next to reach the last message");
        await app.Until(() => !next.IsEnabled, "next off past the last message");
        before = sv.Offset.Y;
        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await DargApp.Settle(150);
        Assert.Equal(before, sv.Offset.Y, 1);
        Assert.Equal("", app.Crashes());
    }

    static bool AtTop(ItemsControl list, ScrollViewer sv, int index) => list.ContainerFromIndex(index) is Control c && c.IsEffectivelyVisible
        && c.TranslatePoint(new Point(0, 0), sv) is { } p && p.Y >= -1 && p.Y <= 12;

    static bool Shows(ItemsControl list, ScrollViewer sv, int index) => list.ContainerFromIndex(index) is Control c && c.IsEffectivelyVisible
        && c.TranslatePoint(new Point(0, 0), sv) is { } p && p.Y >= -1 && p.Y + c.Bounds.Height <= sv.Viewport.Height + 1;
}
