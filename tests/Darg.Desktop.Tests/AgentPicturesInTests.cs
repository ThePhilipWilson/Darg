using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;
using Darg.Desktop.Views;

namespace Darg.Desktop.Tests;

public class AgentPicturesInTests
{
    static string Logo => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Darg.Desktop", "darg.png"));

    static async Task<(AgentViewModel Agent, TextBox Box)> Shown(DargApp app)
    {
        await app.Start();
        var agent = app.Agents.Start("hello", app.Repo, name: "Pictures");
        await app.Until(() => agent.State == AgentState.Idle, "the first turn to end");
        await app.Api("show", new { project = "proj", section = "Agents" });
        app.Agents.Selected = agent;
        await DargApp.Settle();
        var box = app.Window.GetVisualDescendants().OfType<TextBox>().First(b => b.IsEffectivelyVisible && b.Name == "ComposeBox");
        return (agent, box);
    }

    static List<JsonObject> Messages(DargApp app, string containing) => app.ClaudeCalls()
        .Where(c => (string?)c["kind"] == "message" && ((string?)c["text"] ?? "").Contains(containing)).ToList();

    static int Images(JsonObject call) => (call["images"] as JsonArray)?.Count ?? 0;

    [AvaloniaFact]
    public async Task A_pasted_picture_shows_as_a_thumbnail_and_reaches_the_agent_as_an_image()
    {
        using var app = DargApp.Make();
        var (agent, box) = await Shown(app);

        using var logo = new Bitmap(Logo);
        await TopLevel.GetTopLevel(box)!.Clipboard!.SetBitmapAsync(logo);
        box.Focus();
        app.Window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        await app.Until(() => agent.Attachments.Count == 1, "the pasted picture to be attached");
        await DargApp.Settle();
        var path = agent.Attachments[0].Path;
        Assert.True(File.Exists(path), path);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(path).Take(4).ToArray());
        Assert.StartsWith(AgentStore.PicturesFolder(agent.StoreFolder!, agent.Id).Replace('\\', '/'), path);
        Assert.Equal("", box.Text ?? "");

        var strip = app.Window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == "Attached pictures");
        Assert.Contains(strip.GetVisualDescendants().OfType<Image>(), i => i.IsEffectivelyVisible && i.Source is not null && i.Bounds.Height > 0);
        app.Shot("attached");

        agent.Compose = "what is in this picture?";
        agent.SendCommand.Execute(null);
        await app.Until(() => Messages(app, "what is in this picture?").Count == 1, "the message to reach the agent");
        var sent = Messages(app, "what is in this picture?")[0];
        Assert.Equal(1, Images(sent));
        Assert.Equal("image/png", (string?)sent["images"]![0]!["media_type"]);
        Assert.Equal(new FileInfo(path).Length, (long)sent["images"]![0]!["bytes"]!);
        Assert.Contains(MessageImages.Line(path), (string)sent["text"]!);
        Assert.Empty(agent.Attachments);

        var bubble = agent.Items.OfType<UserItem>().Last();
        Assert.Equal("what is in this picture?", bubble.Words);
        Assert.Single(bubble.Pictures);
        await DargApp.Settle();
        app.Shot("sent");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_paste_with_no_picture_still_pastes_text()
    {
        using var app = DargApp.Make();
        var (agent, box) = await Shown(app);

        await TopLevel.GetTopLevel(box)!.Clipboard!.SetTextAsync("plain words");
        box.Focus();
        app.Window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        await app.Until(() => (box.Text ?? "") == "plain words", "the text to be pasted");
        Assert.Empty(agent.Attachments);
    }

    [AvaloniaFact]
    public async Task A_dropped_picture_is_attached_and_one_sent_to_a_closed_session_goes_with_the_resume()
    {
        using var app = DargApp.Make();
        var (agent, box) = await Shown(app);
        var area = app.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SendArea");

        var data = new DataTransfer();
        var item = new DataTransferItem();
        using var logo = new Bitmap(Logo);
        item.SetBitmap(logo);
        data.Add(item);
        var over = new DragEventArgs(DragDrop.DragOverEvent, data, area, new Point(10, 10), KeyModifiers.None);
        area.RaiseEvent(over);
        Assert.Equal(DragDropEffects.Copy, over.DragEffects);
        area.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, area, new Point(10, 10), KeyModifiers.None));
        Assert.Single(agent.Attachments);

        Assert.True(agent.Attach(Logo));
        Assert.Equal(Logo.Replace('\\', '/'), agent.Attachments[1].Path);
        var text = Path.Combine(app.Folder, "notes.png");
        File.WriteAllText(text, "not a picture");
        Assert.False(agent.Attach(text));
        Assert.Equal(2, agent.Attachments.Count);

        agent.CloseCommand.Execute(null);
        await app.Until(() => agent.State is AgentState.Saved or AgentState.Exited, "the session to close");
        agent.SendCommand.Execute(null);
        await app.Until(() => Messages(app, "[image: ").Count == 1, "the resumed session to get the message");
        Assert.Equal(2, Images(Messages(app, "[image: ")[0]));
        Assert.Equal("", app.Crashes());
    }
}
