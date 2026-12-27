namespace Darg.Core.Tests;

public class ProjectDataOnMemoryTests
{
    [Fact]
    public void RemoteOf_reads_origin_from_the_store_not_the_disk()
    {
        var files = new MemoryFileStore();
        files.CreateDirectory(@"R:\repo\.git");
        files.WriteAllText(@"R:\repo\.git\config", "[remote \"up\"]\n\turl = https://example.test/up.git\n[remote \"origin\"]\n\turl = https://example.test/o.git\n");
        Assert.Equal("https://example.test/o.git", ProjectData.RemoteOf(@"R:\repo", files));
        Assert.Null(ProjectData.RemoteOf(@"R:\nowhere", files));
    }

    [Fact]
    public void Exclude_writes_once_into_the_stores_git_folder()
    {
        var files = new MemoryFileStore();
        files.CreateDirectory(@"R:\repo\.git");
        Assert.True(ProjectData.Exclude(@"R:\repo", files: files));
        Assert.False(ProjectData.Exclude(@"R:\repo", files: files));
        Assert.Contains(".darg/", files.ReadAllText(@"R:\repo\.git\info\exclude"));
        Assert.False(ProjectData.Exclude(@"R:\norepo", files: files));
    }
}
