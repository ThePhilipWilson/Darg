using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class PictureHomeKeptTests
{
    [AvaloniaFact]
    public void A_tool_step_reuses_the_picture_home_until_the_store_folder_changes()
    {
        using var app = DargApp.Make();
        var a = Directory.CreateTempSubdirectory("wb-home-a-").FullName;
        var b = Directory.CreateTempSubdirectory("wb-home-b-").FullName;
        try
        {
            var agent = new AgentViewModel(TestServices.In(a), new AgentRecord { Id = "p1", Name = "x", Cwd = a }, a, DiskFileStore.Instance);
            var first = agent.PictureHome();
            Assert.NotNull(first);
            Assert.Same(first, agent.PictureHome());
            agent.StoreFolder = b;
            var moved = agent.PictureHome();
            Assert.NotSame(first, moved);
            Assert.Contains(Path.GetFileName(b), moved!.AgentFolder, StringComparison.OrdinalIgnoreCase);
            Assert.Same(moved, agent.PictureHome());
            agent.PictureHomeKeptMs = 0;
            Assert.NotSame(moved, agent.PictureHome());
        }
        finally { AgentStore.Flush(); Directory.Delete(a, true); Directory.Delete(b, true); }
    }

    [AvaloniaFact]
    public async Task A_tool_call_with_pictures_reads_the_project_list_off_the_UI_thread_only()
    {
        using var app = DargApp.Make();
        var outside = Directory.CreateDirectory(Path.Combine(app.Folder, "Pictures")).FullName;
        var shown = Path.Combine(outside, "made.png");
        File.Copy(Path.Combine(Sandbox.Repo, "assets", "fettle-icon-512.png"), shown);
        var read = Path.Combine(outside, "looked.png");
        File.Copy(Path.Combine(Sandbox.Repo, "assets", "logo.png"), read);
        await app.Start();
        static string Key(string folder) => Path.GetFullPath(folder).TrimEnd('\\', '/');
        var store = Key(AgentStore.Folder("proj", app.Home, app.UserHomeFolder));
        var reads = new ConcurrentQueue<(string What, bool OnUi)>();
        void Seen(string what, string folder)
        {
            if (string.Equals(Key(folder), store, StringComparison.OrdinalIgnoreCase))
                reads.Enqueue((what, Dispatcher.UIThread.CheckAccess()));
        }
        FileReads.Reading += Seen;
        try
        {
            await app.Api("show", new { project = "proj", section = "Agents" });
            app.Agents.NewPrompt = $"FAKE_SHOW {shown.Replace('\\', '/')} FAKE_READ {read.Replace('\\', '/')}";
            app.Agents.StartAgentCommand.Execute(null);
            var agent = app.Agents.Selected!;
            await app.Until(() => !agent.Working && agent.Items.OfType<ToolItem>().Count(t => t.Name is "Bash" or "Read") >= 2, "both picture steps and the turn's end");
            ToolItem.WaitForCopies(TimeSpan.FromSeconds(10));
            var script = agent.Items.OfType<ToolItem>().First(t => t.Name == "Bash" && t.HasGallery);
            var looked = agent.Items.OfType<ToolItem>().First(t => t.Name == "Read" && t.HasImage);
            await app.Until(() => script.Gallery.Single().Picture.Copy is not null && looked.ImageCopy is not null, "the copies of both pictures");
            Assert.Contains(reads, r => r.What == "path tokens");
            Assert.Contains(reads, r => r.What == "full pictures");
            Assert.DoesNotContain(reads, r => r.OnUi);
        }
        finally { FileReads.Reading -= Seen; }
    }
}
