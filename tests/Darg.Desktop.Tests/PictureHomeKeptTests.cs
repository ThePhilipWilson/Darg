using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0279: every tool call and result asked for the agent's picture home, which read the instance config's stamp and
/// every repo folder on the UI thread. It is kept per store folder, so a burst of steps shares one lookup.</summary>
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
            Assert.Same(first, agent.PictureHome()); // not made again per step
            agent.StoreFolder = b;
            var moved = agent.PictureHome();
            Assert.NotSame(first, moved);
            Assert.Contains(Path.GetFileName(b), moved!.AgentFolder, StringComparison.OrdinalIgnoreCase);
            Assert.Same(moved, agent.PictureHome());
            agent.PictureHomeKeptMs = 0; // kept for no time: made afresh each ask, as it is once the 30 s have passed
            Assert.NotSame(moved, agent.PictureHome());
        }
        finally { AgentStore.Flush(); Directory.Delete(a, true); Directory.Delete(b, true); }
    }

    /// <summary>WOR-0358: what was kept for 30 s was still worked out on the UI thread as a tool call arrived, reading the
    /// instance's project list (646 ms in a load run with the drive busy). Now only the folder's name is known at once; the
    /// tokens and the Keep whole pictures setting are read by the copy's own task, so no tool call or result reads them on
    /// the UI thread.</summary>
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
            // the lookup did happen (the copies needed it), and never on the UI thread
            Assert.Contains(reads, r => r.What == "path tokens");
            Assert.Contains(reads, r => r.What == "full pictures");
            Assert.DoesNotContain(reads, r => r.OnUi);
        }
        finally { FileReads.Reading -= Seen; }
    }
}
