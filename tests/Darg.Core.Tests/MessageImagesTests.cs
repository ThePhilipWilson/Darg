using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0400: the pictures a message to an agent carries, named on lines of their own.</summary>
public class MessageImagesTests
{
    [Fact]
    public void A_message_names_its_pictures_on_lines_of_their_own_and_shows_without_them()
    {
        var sent = MessageImages.With("what is this?", [@"C:\a\one.png", "C:/b/two.JPG"]);
        Assert.Equal("what is this?\n\n[image: C:/a/one.png]\n[image: C:/b/two.JPG]", sent);
        Assert.Equal(["C:/a/one.png", "C:/b/two.JPG"], MessageImages.Named(sent));
        Assert.Equal("what is this?", MessageImages.Words(sent));
        Assert.Equal("[image: C:/a/one.png]", MessageImages.With("", ["C:/a/one.png"]));
        Assert.Equal("just words", MessageImages.With("just words", []));
    }

    [Fact]
    public void Only_a_whole_line_naming_a_picture_counts()
    {
        var text = "see [image: C:/a/one.png] inline\n[image: C:/a/notes.txt]\n  [image: C:/a/x.webp]  \n[image: C:/a/x.webp]";
        Assert.Equal(["C:/a/x.webp"], MessageImages.Named(text)); // inline and not-a-picture left alone, a repeat once
        Assert.Equal("see [image: C:/a/one.png] inline\n[image: C:/a/notes.txt]", MessageImages.Words(text));
        Assert.Empty(MessageImages.Named(null));
    }

    [Fact]
    public void Only_pictures_on_this_machine_are_sent_and_a_pasted_one_goes_in_the_agents_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-msgimg-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = Path.Combine(dir, "agents");
            var at = MessageImages.PastedPath(store, "a1", Path.Combine(dir, "shots"), new DateTime(2026, 12, 7, 10, 0, 0), DiskFileStore.Instance);
            Assert.Equal(Path.Combine(AgentStore.PicturesFolder(store, "a1"), "pasted-20261207-100000-000.png").Replace('\\', '/'), at);
            File.WriteAllBytes(at, [1]);
            var again = MessageImages.PastedPath(store, "a1", Path.Combine(dir, "shots"), new DateTime(2026, 12, 7, 10, 0, 0), DiskFileStore.Instance);
            Assert.EndsWith("pasted-20261207-100000-000-2.png", again); // never over one already there
            Assert.StartsWith(Path.Combine(dir, "shots").Replace('\\', '/'), MessageImages.PastedPath(null, "a1", Path.Combine(dir, "shots"), DateTime.Now, DiskFileStore.Instance));

            var sent = MessageImages.With("look", [at, Path.Combine(dir, "gone.png")]);
            Assert.Equal([at], MessageImages.In(sent, DiskFileStore.Instance));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
