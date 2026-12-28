using Darg.Core;

namespace Darg.Core.Tests;

public sealed class DargBranchPureTests
{
    static readonly byte[] Picture = [0x89, 0x50, 0x4E, 0x47, 0, 1, 2, 3, 0, 0xFF];

    [Theory]
    [InlineData(@"D:\Vault\Code\Proj\tasks", @"…\Proj\tasks")]
    [InlineData(@"D:\Vault\Code\Proj\tasks\", @"…\Proj\tasks")]
    [InlineData("/Users/me/vault/Proj/notes", "…/Proj/notes")]
    [InlineData(@"D:\Proj\tasks", @"D:\Proj\tasks")]
    public void ShortPath_keeps_the_last_two_folders(string path, string shown) =>
        Assert.Equal(shown, DargBranch.ShortPath(path));

    [Fact]
    public void Text_differing_only_in_line_endings_is_the_same_file_but_a_picture_is_compared_byte_for_byte()
    {
        Assert.True(DargBranch.SameContent("a\r\nb\r\n"u8.ToArray(), "a\nb\n"u8.ToArray()));
        Assert.False(DargBranch.SameContent("a\nb\n"u8.ToArray(), "a\nc\n"u8.ToArray()));
        Assert.False(DargBranch.SameContent([0, 13, 10, 1], [0, 10, 1]));
        Assert.True(DargBranch.SameContent(Picture, [.. Picture]));
    }
}
