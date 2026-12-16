using Darg.Core.Git;

namespace Darg.Core.Tests;

/// <summary>GitHub.Clone's refusals (WOR-0507), on a <see cref="MemoryFileStore"/>: the folder checks come before gh runs, so
/// these need no folder, no gh and no network.</summary>
public class GitHubCloneFilesTests
{
    static readonly string Parent = Path.Combine(Path.GetTempPath(), "darg-clone-seam", "code");
    static readonly string Target = Path.Combine(Parent, "Repo");
    const string Url = "https://github.com/example-studio/Repo.git";

    static string? Clone(MemoryFileStore files) => GitHub.Clone(Url, Target, null, TimeSpan.FromSeconds(1), files, Darg.Core.Git.Adapters.HubClis.Real);

    [Fact]
    public void A_folder_that_isnt_there_to_clone_into_is_refused()
    {
        var say = Clone(new MemoryFileStore());
        Assert.Contains("isn't there", say);
        Assert.Contains("code", say);
    }

    [Fact]
    public void A_target_that_holds_something_is_refused_and_left_alone()
    {
        var files = new MemoryFileStore().With(Path.Combine(Target, "readme.md"), "mine");
        var say = Clone(files);
        Assert.Contains("is already there", say);
        Assert.Equal("mine", files.ReadAllText(Path.Combine(Target, "readme.md")));
    }

    [Fact]
    public void A_target_that_is_a_file_is_refused()
    {
        var files = new MemoryFileStore().With(Target, "a file");
        files.CreateDirectory(Parent);
        Assert.Contains("is already there", Clone(files));
    }
}
