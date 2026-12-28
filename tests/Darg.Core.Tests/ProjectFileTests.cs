using System.Text.Json;
using System.Text.Json.Nodes;
using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class ProjectFileTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-pf-" + Guid.NewGuid().ToString("N"));
    string P => Path.Combine(_dir, "project.json");
    public ProjectFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    const string Hand = """
        {
          // a hand-written file
          "version": 1,
          "id": "alpha",
          "name": "Alpha",
          "color": "#aabbcc",
          "github": "example-studio",
          "commands": [
            { "name": "Dev", "command": "npm run dev", "cwd": "web" },
            { "name": "Mac only", "command": "open .", "os": "mac", },
          ],
          "commits": { "Site": "ask", "docs": "push" },
          "preview": { "command": "npm run dev", "cwd": "web", "url": "http://localhost:3000" },
          "features": ["board", "docs"],
          "repos": [ { "folder": "Site", "remote": "https://github.com/example-studio/site.git" }, { "folder": "Tools" } ],
          "futureKey": { "n": 3 },
        }
        """;

    string WriteHand() { File.WriteAllText(P, Hand); return P; }

    [Fact]
    public void Reads_a_hand_written_file_with_comments_and_trailing_commas()
    {
        File.WriteAllText(P, Hand);
        var r = ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Null(r.Error);
        var f = r.File!;
        Assert.Equal(("alpha", "Alpha", "#aabbcc", "example-studio"), (f.Id, f.Name, f.Color, f.GitHub));
        Assert.Equal(2, f.Commands.Count);
        Assert.Null(f.Commands[0].Os);
        Assert.Equal("web", f.Commands[0].Cwd);
        Assert.Equal("mac", f.Commands[1].Os);
        Assert.Equal("push", f.Commits["docs"]);
        Assert.Equal("http://localhost:3000", f.Preview!.Url);
        Assert.Equal(["board", "docs"], f.Features);
        Assert.Equal(["Site", "Tools"], f.Repos.Select(x => x.Folder));
        Assert.Equal("https://github.com/example-studio/site.git", f.Repos[0].Remote);
        Assert.Null(f.Repos[1].Remote);
    }

    [Fact]
    public void A_missing_file_is_not_an_error()
    {
        var r = ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.False(r.Exists);
        Assert.Null(r.File);
        Assert.Null(r.Error);
    }

    [Fact]
    public void Round_trips_and_creates_the_folder()
    {
        var path = Path.Combine(_dir, "sub", "project.json");
        var f = ProjectFile.Read(WriteHand(), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.True(f.Write(path, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Wrote);
        var back = ProjectFile.Read(path, Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        Assert.Equal(f.Id, back.Id);
        Assert.Equal(f.Commands.Select(c => (c.Name, c.Command, c.Cwd, c.Os)), back.Commands.Select(c => (c.Name, c.Command, c.Cwd, c.Os)));
        Assert.Equal(f.Commits, back.Commits);
        Assert.Equal(f.Features, back.Features);
        Assert.Equal(f.Repos.Select(r => (r.Folder, r.Remote)), back.Repos.Select(r => (r.Folder, r.Remote)));
        Assert.Equal(f.Preview!.Cwd, back.Preview!.Cwd);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void An_unknown_key_survives_a_rewrite_even_one_added_on_disk_meanwhile()
    {
        var f = ProjectFile.Read(WriteHand(), Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        f.Name = "Alpha 2";
        var o = JsonNode.Parse(File.ReadAllText(P), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        o["laterKey"] = "kept";
        File.WriteAllText(P, o.ToJsonString());
        Assert.True(f.Write(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Wrote);
        var text = File.ReadAllText(P);
        Assert.Contains("futureKey", text);
        Assert.Contains("laterKey", text);
        Assert.Equal("Alpha 2", ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!.Name);
    }

    [Fact]
    public void A_broken_file_is_reported_and_never_overwritten()
    {
        const string broken = "{ \"id\": \"alpha\", \"name\": ";
        File.WriteAllText(P, broken);
        var r = ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Null(r.File);
        Assert.True(r.Exists);
        Assert.False(string.IsNullOrEmpty(r.Error));

        var w = new ProjectFile { Id = "x", Name = "X" }.Write(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.False(w.Wrote);
        Assert.NotNull(w.Error);
        Assert.Equal(broken, File.ReadAllText(P));

        File.WriteAllText(P, "[1, 2]");
        Assert.NotNull(ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Error);
        Assert.NotNull(new ProjectFile().Write(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Error);
        Assert.Equal("[1, 2]", File.ReadAllText(P));
    }

    [Fact]
    public void A_rewrite_after_no_edit_leaves_the_file_untouched()
    {
        WriteHand();
        var past = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(P, past);
        var before = File.ReadAllText(P);

        var w = ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!.Write(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.False(w.Wrote);
        Assert.Null(w.Error);
        Assert.Equal(past, File.GetLastWriteTimeUtc(P));
        Assert.Equal(before, File.ReadAllText(P));

        var f = ProjectFile.Read(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).File!;
        f.Color = "#000000";
        Assert.True(f.Write(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Wrote);
        File.SetLastWriteTimeUtc(P, past);
        Assert.False(f.Write(P, Darg.Core.Platform.Adapters.DiskFileStore.Instance).Wrote);
        Assert.Equal(past, File.GetLastWriteTimeUtc(P));
    }
}
