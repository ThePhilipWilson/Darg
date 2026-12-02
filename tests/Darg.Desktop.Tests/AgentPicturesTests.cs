using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>AGE-0004: the pictures an agent's transcript shows go with it. An image a tool sends back is written into the
/// agent's own folder in .darg, not the instance's; a picture from outside the project gets a copy there, which shows
/// when the transcript comes back on a machine without the original, saying which machine has it.</summary>
public class AgentPicturesTests
{
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    static string Picture(string folder, string name)
    {
        var file = Path.Combine(Directory.CreateDirectory(folder).FullName, name);
        File.WriteAllBytes(file, Png);
        return file;
    }

    static readonly MachineMark Mac = new("mac-1", "Studio-Mac", "mac");

    static string Fwd(string path) => path.Replace('\\', '/');

    [AvaloniaFact]
    public async Task A_tool_image_lands_in_the_agents_folder_and_pictures_from_outside_show_from_their_copies_once_gone()
    {
        using var app = DargApp.Make();
        var outside = Path.Combine(app.Folder, "Pictures"); // not under the repo, the instance or the home folder
        var shot = Picture(outside, "shot.png");
        var made = Path.Combine(outside, "made.png");
        File.Copy(Path.Combine(Sandbox.Repo, "assets", "fettle-icon-512.png"), made); // one to see in the shot
        var looked = Path.Combine(outside, "looked.png");
        File.Copy(Path.Combine(Sandbox.Repo, "assets", "logo.png"), looked);
        // a picture git tracks in the project's repo: a clone has it, so nothing of it is kept with the agent
        var tracked = Path.Combine(Directory.CreateDirectory(Path.Combine(app.Repo, "art")).FullName, "tracked.png");
        File.Copy(Path.Combine(Sandbox.Repo, "assets", "logo.png"), tracked);
        Git(app.Repo, "add", "art/tracked.png");
        Git(app.Repo, "commit", "-q", "-m", "a picture");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Agents" });
        app.Agents.NewPrompt = $"FAKE_IMAGE {Fwd(shot)} FAKE_SHOW {Fwd(made)} FAKE_READ {Fwd(looked)} FAKE_READ {Fwd(tracked)}";
        app.Agents.StartAgentCommand.Execute(null);
        var agent = app.Agents.Selected!;
        ToolItem Step(AgentViewModel a, string name) => a.Items.OfType<ToolItem>().First(t => t.Name == name);
        await app.Until(() => agent.Items.OfType<ToolItem>().Count(t => t.Name is "mcp__fake__screenshot" or "Bash" or "Read") >= 4, "the four picture steps");
        await app.Until(() => !agent.Working, "its turn to end");
        ToolItem.WaitForCopies(TimeSpan.FromSeconds(10));
        var screenshot = Step(agent, "mcp__fake__screenshot");
        var script = agent.Items.OfType<ToolItem>().First(t => t.Name == "Bash" && t.HasGallery);
        var read = agent.Items.OfType<ToolItem>().First(t => t.Name == "Read" && t.ImagePath == Fwd(looked));
        var readTracked = agent.Items.OfType<ToolItem>().First(t => t.Name == "Read" && t.ImagePath == Fwd(tracked));
        await app.Until(() => script.Gallery.Single().Picture.Copy is not null && read.ImageCopy is not null, "the copies of the pictures from outside");

        var previews = Path.Combine(app.Repo, ".darg", "agents", agent.Id, "previews");
        var sent = screenshot.Gallery.Single().File;
        Assert.True(AgentPictures.Under(sent, previews), $"the tool's image is in the agent's folder: {sent}");
        Assert.True(File.Exists(sent));
        Assert.Equal(Png, File.ReadAllBytes(sent));
        Assert.Null(screenshot.Gallery.Single().Picture.Copy); // already the agent's own: no copy
        Assert.False(Directory.Exists(Path.Combine(app.Home, "previews")), "nothing written to the instance's previews");
        var madeCopy = script.Gallery.Single().Picture.Copy!;
        Assert.True(AgentPictures.Under(madeCopy, previews) && File.Exists(madeCopy), madeCopy);
        Assert.True(AgentPictures.Under(read.ImageCopy!, previews) && File.Exists(read.ImageCopy), read.ImageCopy);
        // a Read's result carries the picture's bytes, as the real CLI's does: they are the file it points at, so they
        // are neither written whole into .darg nor shown a second time (QA, 2026-12-01)
        Assert.True(read.HasImage);
        Assert.False(read.HasGallery, "the read picture shows once, from its file");
        Assert.True(readTracked.HasImage);
        Assert.False(readTracked.HasGallery, "the tracked picture shows once, from its file");
        Assert.Null(readTracked.ImageCopy); // a clone has it: no copy
        var logo = File.ReadAllBytes(looked);
        var kept = Directory.GetFiles(previews).Select(Path.GetFullPath).Order().ToList();
        Assert.Equal(new[] { sent, madeCopy, read.ImageCopy! }.Select(Path.GetFullPath).Order(), kept);
        Assert.DoesNotContain(kept, f => File.ReadAllBytes(f).SequenceEqual(logo));
        // each copy the size its step shows it, though they share a name's start: a Read 520 wide, a script's 260 high
        Assert.Contains("-520x", Path.GetFileName(read.ImageCopy));
        Assert.Contains("x260", Path.GetFileName(madeCopy));
        var id = agent.Id;

        // the transcript comes back where the originals aren't, saved by another machine
        await app.Reopen(() =>
        {
            File.Delete(made);
            File.Delete(looked);
            var file = AgentStore.PathOf(AgentStore.Folder("proj", app.Home), id);
            var text = File.ReadAllText(file);
            Assert.Contains("{darg}/agents/" + id + "/previews/", text); // as tokens, so the Mac reads them (AGE-0001)
            // its steps ran on the Mac (AGE-0006's mark); the agent itself stays this machine's, so it isn't "running on" there
            var store = AgentStore.Folder("proj", app.Home);
            var r = AgentStore.List(store).Single(x => x.Id == id);
            Assert.Contains(r.Items, i => i.Machine is not null);
            foreach (var i in r.Items) if (i.Machine is not null) i.Machine = Mac;
            AgentStore.Save(store, r);
        });

        var back = app.Agents.Agents.Single(a => a.Id == id);
        var backScript = back.Items.OfType<ToolItem>().First(t => t.Name == "Bash" && t.HasGallery);
        Assert.Equal(madeCopy, backScript.Gallery.Single().File);
        Assert.Equal(Fwd(made), backScript.Gallery.Single().Path); // as the script printed it
        Assert.Contains($"is on the Mac, at {Fwd(made)}", backScript.CopyNote);
        Assert.Contains("the Mac", backScript.Gallery.Single().Tip);
        var backRead = back.Items.OfType<ToolItem>().First(t => t.Name == "Read" && t.ImagePath == Fwd(looked));
        Assert.True(backRead.HasImage, "the read picture shows from its copy");
        Assert.Contains("the Mac", backRead.CopyNote);
        Assert.True(Step(back, "mcp__fake__screenshot").HasGallery, "the tool's image is still shown from the agent's folder");
        await app.Api("show", new { project = "proj", section = "Agents" });
        app.Agents.Selected = back;
        await DargApp.Settle(300);
        app.Shot("pictures-from-copies");

        // saved again here, the originals' paths are kept for the machine that has them
        app.Main.SaveAll();
        AgentStore.Flush();
        var record = AgentStore.List(AgentStore.Folder("proj", app.Home)).Single(r => r.Id == id);
        Assert.True(new FileInfo(madeCopy).Length < new FileInfo(Path.Combine(Sandbox.Repo, "assets", "fettle-icon-512.png")).Length, "a thumbnail, not the whole file");
        Assert.Contains(record.Items, i => i.Images?.Contains(Fwd(made)) == true && i.ImageCopies?.Contains(madeCopy) == true && i.Machine == Mac);
        Assert.Contains(record.Items, i => i.ImagePath == Fwd(looked) && i.ImageCopy is not null);
        var trackedStep = Assert.Single(record.Items, i => i.Name == "Read" && i.ImagePath is { } p && AgentPictures.Under(p, tracked));
        Assert.Null(trackedStep.ImageCopy);
        Assert.Null(trackedStep.Images);
        Assert.Contains("/art/tracked.png", File.ReadAllText(AgentStore.PathOf(AgentStore.Folder("proj", app.Home), id)));
        Assert.Contains(back.Items.OfType<ToolItem>(), t => t.Name == "Read" && t.HasImage && t.ImagePath is { } p && AgentPictures.Under(p, tracked));
        Assert.Equal("", app.Crashes());
    }

    static void Git(string cwd, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException(p.StandardError.ReadToEnd());
    }
}
