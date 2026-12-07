using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0401: Fettle's box takes pictures as an agent's send box does (WOR-0400): Ctrl+V of a picture, a dropped
/// picture or a picked file is attached with a thumbnail and goes to Fettle's session with the message as an image block,
/// for a new chat and for one carrying on. Before, Fettle's box took text only.</summary>
public class FettlePicturesTests
{
    static string Logo => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Darg.Desktop", "darg.png"));

    static async Task<TextBox> Opened(DargApp app)
    {
        await app.Start();
        app.Main.Mascot.Open = true;
        await DargApp.Settle();
        return app.Window.GetVisualDescendants().OfType<TextBox>().First(b => b.IsEffectivelyVisible && b.Name == "MascotBox");
    }

    static List<JsonObject> Messages(DargApp app, string containing) => app.ClaudeCalls()
        .Where(c => (string?)c["kind"] == "message" && ((string?)c["text"] ?? "").Contains(containing)).ToList();

    static int Images(JsonObject call) => (call["images"] as JsonArray)?.Count ?? 0;

    [AvaloniaFact]
    public async Task A_pasted_picture_shows_as_a_thumbnail_and_reaches_Fettle_as_an_image()
    {
        using var app = DargApp.Make();
        var box = await Opened(app);
        var fettle = app.Main.Mascot;

        using var logo = new Bitmap(Logo); // the headless clipboard hands back this very bitmap, so it lives until the paste
        await TopLevel.GetTopLevel(box)!.Clipboard!.SetBitmapAsync(logo);
        box.Focus();
        app.Window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        await app.Until(() => fettle.Attachments.Count == 1, "the pasted picture to be attached");
        await DargApp.Settle();
        var path = fettle.Attachments[0].Path;
        Assert.True(File.Exists(path), path);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(path).Take(4).ToArray());
        Assert.Equal("", box.Text ?? ""); // no text pasted in its place

        var strip = app.Window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == "Pictures for Fettle");
        Assert.Contains(strip.GetVisualDescendants().OfType<Image>(), i => i.IsEffectivelyVisible && i.Source is not null && i.Bounds.Height > 0);
        app.Shot("attached");

        // a new chat: its first message carries the picture
        fettle.Compose = "what is in this picture?";
        fettle.SendCommand.Execute(null);
        await app.Until(() => Messages(app, "what is in this picture?").Count == 1, "the message to reach Fettle");
        var sent = Messages(app, "what is in this picture?")[0];
        Assert.Equal(1, Images(sent));
        Assert.Equal("image/png", (string?)sent["images"]![0]!["media_type"]);
        Assert.Equal(new FileInfo(path).Length, (long)sent["images"]![0]!["bytes"]!);
        Assert.Contains(MessageImages.Line(path), (string)sent["text"]!); // Fettle knows the file too
        Assert.Empty(fettle.Attachments); // the box is clear for the next
        Assert.False(fettle.HasAttachments);
        Assert.DoesNotContain("[image:", fettle.Agent!.Name);

        var bubble = fettle.Agent.Items.OfType<UserItem>().First();
        Assert.Equal("what is in this picture?", bubble.Words);
        Assert.Single(bubble.Pictures);
        await app.Until(() => fettle.Agent.State == AgentState.Idle, "Fettle's first turn to end");

        // carrying on in that chat: a dropped picture and a picked file, sent with nothing typed
        var area = app.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FettleSendArea");
        var data = new DataTransfer();
        var item = new DataTransferItem();
        using var dropped = new Bitmap(Logo);
        item.SetBitmap(dropped);
        data.Add(item);
        var over = new DragEventArgs(DragDrop.DragOverEvent, data, area, new Point(10, 10), KeyModifiers.None);
        area.RaiseEvent(over);
        Assert.Equal(DragDropEffects.Copy, over.DragEffects);
        area.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, area, new Point(10, 10), KeyModifiers.None));
        Assert.Single(fettle.Attachments);
        Assert.StartsWith(AgentStore.PicturesFolder(fettle.Agent.StoreFolder!, fettle.Agent.Id).Replace('\\', '/'), fettle.Attachments[0].Path); // with the chat open, it goes with the chat
        Assert.True(fettle.Attach(Logo)); // a picked file goes in as it is
        Assert.Equal(Logo.Replace('\\', '/'), fettle.Attachments[1].Path);
        await DargApp.Settle();
        app.Shot("two attached");

        fettle.SendCommand.Execute(null);
        await app.Until(() => Messages(app, "What do you make of this picture?").Count == 1, "the pictures alone to reach Fettle");
        Assert.Equal(2, Images(Messages(app, "What do you make of this picture?")[0]));
        await DargApp.Settle();
        app.Shot("sent");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_paste_with_no_picture_still_pastes_text_and_a_file_that_isnt_one_is_refused()
    {
        using var app = DargApp.Make();
        var box = await Opened(app);
        var fettle = app.Main.Mascot;

        await TopLevel.GetTopLevel(box)!.Clipboard!.SetTextAsync("plain words");
        box.Focus();
        app.Window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        await app.Until(() => (box.Text ?? "") == "plain words", "the text to be pasted");
        Assert.Empty(fettle.Attachments);

        var text = Path.Combine(app.Folder, "notes.png");
        File.WriteAllText(text, "not a picture");
        Assert.False(fettle.Attach(text));
        Assert.Empty(fettle.Attachments);
        Assert.Contains("isn't a picture", fettle.AttachNote);
        await DargApp.Settle();
        Assert.Contains(app.Window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && (t.Text ?? "").Contains("isn't a picture"));
    }
}
