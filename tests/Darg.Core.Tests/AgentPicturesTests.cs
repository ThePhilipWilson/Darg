using System.Diagnostics;
using System.Text.Json;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AGE-0004: the pictures an agent's transcript shows go with it: previews in its own folder, a copy of one another
/// machine won't have, and the instance's old previews folder moved into the agents that show them, the rest deleted.</summary>
public sealed class AgentPicturesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wb-pics-").FullName;
    string Dir(string rel) => Directory.CreateDirectory(Path.Combine(_dir, rel)).FullName;
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    (string Instance, string Repo) Setup()
    {
        var instance = Dir("inst");
        var repo = Dir("repo");
        Git(repo, "init", "-q");
        new InstanceConfig { Projects = [new() { Id = "p", Name = "P", Repos = [repo] }] }.Save(instance);
        return (instance, repo);
    }

    string Picture(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name);
        File.WriteAllBytes(file, Png);
        return file;
    }

    static ItemRecord Tool(string? imagePath = null, params string[] images) =>
        new() { Kind = "tool", Name = "Bash", ImagePath = imagePath, Images = images.Length > 0 ? [.. images] : null };

    [Fact]
    public void Migrate_moves_the_previews_saved_agents_show_into_their_folders_and_deletes_the_rest()
    {
        var (instance, repo) = Setup();
        var previews = Path.Combine(instance, "previews");
        var a = Picture(previews, "20261120-101010-aaaaaa.png");
        var b = Picture(previews, "20261120-101011-bbbbbb.png");
        var shared = Picture(previews, "20261120-101012-cccccc.png");
        var orphan = Picture(previews, "20261120-101013-dddddd.png");
        var named = Picture(previews, "20261120-101014-eeeeee.png");
        // an agent still in the old layout (AGE-0003 moves it first), a project chat already in .darg, a chat of no project
        var legacy = Path.Combine(instance, "agents", "p");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "a1.json"), JsonSerializer.Serialize(new
        {
            id = "a1", name = "a1", cwd = repo, updated = DateTime.Now,
            items = new object[] { new { kind = "tool", name = "mcp__x__shot", images = new[] { a, shared } } },
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        AgentStore.Save(AgentStore.ChatsFolder("p", instance), new AgentRecord { Id = "c1", Cwd = instance, Items = [Tool(imagePath: b)] });
        AgentStore.Save(AgentStore.ChatsFolder(null, instance), new AgentRecord { Id = "c2", Cwd = instance, Items = [Tool(null, shared)] });
        // a record that won't read still names one: it stays
        File.WriteAllText(Path.Combine(instance, "agents", "p", "broken.json"), "{ not json " + Path.GetFileName(named));

        var said = ProjectData.Migrate(instance);

        Assert.Contains("Moved 3 preview pictures into the agents' folders that show them.", said);
        Assert.Contains("Deleted 1 old preview picture no saved agent showed", said);
        var a1 = Assert.Single(AgentStore.List(AgentStore.Folder("p", instance)));
        var a1Pics = AgentStore.PicturesFolder(AgentStore.Folder("p", instance), "a1");
        Assert.Equal([Path.Combine(a1Pics, Path.GetFileName(a)), Path.Combine(a1Pics, Path.GetFileName(shared))], a1.Items.Single().Images);
        var c1 = Assert.Single(AgentStore.List(AgentStore.ChatsFolder("p", instance)));
        Assert.Equal(Path.Combine(repo, ".darg", "chats", "c1", "previews", Path.GetFileName(b)), c1.Items.Single().ImagePath);
        var c2 = Assert.Single(AgentStore.List(AgentStore.ChatsFolder(null, instance)));
        Assert.Equal(Path.Combine(instance, "synced", "chats", "c2", "previews", Path.GetFileName(shared)), c2.Items.Single().Images!.Single());
        foreach (var r in new[] { a1, c1, c2 })
        foreach (var p in r.Items.SelectMany(i => (i.Images ?? []).Append(i.ImagePath)).OfType<string>())
        {
            Assert.True(File.Exists(p), p);
            Assert.False(AgentPictures.Under(p, previews), "no preview a saved agent points at is left in the instance folder");
        }
        Assert.Contains("{darg}/chats/c1/previews/", File.ReadAllText(AgentStore.PathOf(AgentStore.ChatsFolder("p", instance), "c1")));
        Assert.False(File.Exists(orphan), "a preview no saved agent shows is deleted");
        Assert.Equal([named], Directory.GetFiles(previews)); // the unread record's

        Assert.Equal("", ProjectData.Migrate(instance));
    }

    [Fact]
    public void A_picture_needs_a_copy_unless_a_clone_or_the_synced_dot_darg_has_it()
    {
        var (instance, repo) = Setup();
        var tracked = Picture(Path.Combine(repo, "art"), "logo.png");
        Git(repo, "add", "art/logo.png");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "logo");
        var untracked = Picture(Path.Combine(repo, "art"), "new.png");
        var ignored = Picture(Path.Combine(repo, ".shots"), "shot.png");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), ".shots/\n");
        var store = AgentStore.Folder("p", instance);
        var agent = AgentStore.AgentFolder(store, "a1");
        var own = Picture(AgentPictures.Folder(agent), "x.png");
        var report = Picture(Path.Combine(repo, ".darg", "reports"), "r.png");
        var outside = Picture(Dir("Pictures"), "screen.png");
        var inInstance = Picture(Path.Combine(instance, "previews"), "old.png");
        var tokens = PathTokens.ForStore(store);

        Assert.False(AgentPictures.NeedsCopy(tracked, agent, tokens), "tracked in a project repo");
        Assert.False(AgentPictures.NeedsCopy(own, agent, tokens), "in the agent's own folder");
        Assert.False(AgentPictures.NeedsCopy(report, agent, tokens), "in the project's .darg");
        Assert.True(AgentPictures.NeedsCopy(untracked, agent, tokens), "in a repo but not tracked");
        Assert.True(AgentPictures.NeedsCopy(ignored, agent, tokens), "in a repo but ignored");
        Assert.True(AgentPictures.NeedsCopy(outside, agent, tokens), "outside the project");
        Assert.True(AgentPictures.NeedsCopy(inInstance, agent, tokens), "in the instance folder");
        Assert.True(AgentPictures.NeedsCopy(tracked.Replace('\\', '/'), agent, tokens) == false, "another spelling of a tracked one");
    }

    [Fact]
    public void A_copy_has_one_name_per_original_and_two_originals_named_alike_get_two()
    {
        var one = AgentPictures.CopyName(@"D:\art\out\00001.png");
        Assert.Equal(one, AgentPictures.CopyName("D:/art/out/00001.png"));
        Assert.NotEqual(one, AgentPictures.CopyName(@"D:\art\other\00001.png"));
        Assert.EndsWith(".png", AgentPictures.CopyName(@"D:\art\photo.jpg"));
        Assert.EndsWith(".jpg", AgentPictures.CopyName(@"D:\art\photo.jpg", full: true));
        // a thumbnail's size is in its name, so two steps showing one original at two sizes keep two copies; a whole copy is one
        Assert.NotEqual(AgentPictures.CopyName("D:/art/out/00001.png", size: "520x335"), AgentPictures.CopyName("D:/art/out/00001.png", size: "403x260"));
        Assert.EndsWith("-520x335.png", AgentPictures.CopyName("D:/art/out/00001.png", size: "520x335"));
        Assert.Equal(AgentPictures.CopyName("D:/art/photo.jpg", true, "520x335"), AgentPictures.CopyName("D:/art/photo.jpg", true, "403x260"));
    }

    [Fact]
    public void An_agent_moving_store_takes_its_pictures_and_its_record_follows()
    {
        var (instance, repo) = Setup();
        var from = AgentStore.ChatsFolder(null, instance);
        var to = AgentStore.ChatsFolder("p", instance);
        var preview = Picture(AgentStore.PicturesFolder(from, "c1"), "shot.png");
        var copy = Picture(AgentStore.PicturesFolder(from, "c1"), "copy-1234-screen.png");
        var outside = Path.Combine(_dir, "Pictures", "screen.png");
        var r = new AgentRecord { Id = "c1", Cwd = instance, Items = [new ItemRecord { Kind = "tool", Images = [preview, outside], ImageCopies = [null, copy], Machine = new MachineMark("pc-1", "PC", "windows") }] };
        AgentStore.Save(from, r);

        AgentStore.Move(from, to, r);
        AgentStore.FlushDeletes(); // the old folder's delete may outlast Delete's wait on a loaded machine (WOR-0328)

        Assert.False(Directory.Exists(AgentStore.AgentFolder(from, "c1")));
        var moved = Assert.Single(AgentStore.List(to)).Items.Single();
        var pics = AgentStore.PicturesFolder(to, "c1");
        Assert.Equal([Path.Combine(pics, "shot.png"), outside], moved.Images);
        Assert.Equal([null, Path.Combine(pics, "copy-1234-screen.png")], moved.ImageCopies);
        Assert.Equal(new MachineMark("pc-1", "PC", "windows"), moved.Machine);
        Assert.True(File.Exists(Path.Combine(pics, "shot.png")) && File.Exists(Path.Combine(pics, "copy-1234-screen.png")));
    }

    [Fact]
    public void Copies_are_written_as_tokens_and_read_back_as_this_machines_paths()
    {
        var (instance, repo) = Setup();
        var store = AgentStore.Folder("p", instance);
        var copy = Path.Combine(AgentStore.PicturesFolder(store, "a1"), "copy-1-x.png");
        AgentStore.Save(store, new AgentRecord { Id = "a1", Cwd = repo, Items = [new ItemRecord { Kind = "tool", ImagePath = @"E:\Forge\out.png", ImageCopy = copy, ImageCopies = [null, copy] }] });

        var raw = File.ReadAllText(AgentStore.PathOf(store, "a1"));
        Assert.Contains("\"{darg}/agents/a1/previews/copy-1-x.png\"", raw);
        var back = Assert.Single(AgentStore.List(store)).Items.Single();
        Assert.Equal(copy, back.ImageCopy);
        Assert.Equal([null, copy], back.ImageCopies);
        Assert.Equal(@"E:\Forge\out.png", back.ImagePath);
    }

    static void Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {err}");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git's objects are read-only
            Directory.Delete(_dir, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
