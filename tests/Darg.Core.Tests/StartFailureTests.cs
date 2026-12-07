using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0395: what a process Windows couldn't start for want of memory gives back, as measured with 250 git calls
/// at once at 95% commit, against what a process that ran and failed gives back.</summary>
public class StartFailureTests
{
    [Theory]
    [InlineData(unchecked((int)0xC000012D), "", "")] // the commit limit
    [InlineData(unchecked((int)0xC0000142), "", "")] // its DLLs failed to load
    [InlineData(unchecked((int)0xC0000017), "", " \n")] // no memory
    [InlineData(1, "", "error launching git: The paging file is too small for this operation to complete.\n")]
    [InlineData(1, "", "error launching git: Not enough memory resources are available to process this command.\r\n")]
    public void A_start_Windows_refused_is_one(int code, string output, string error) =>
        Assert.True(StartFailure.Is(code, output, error));

    [Theory]
    [InlineData(0, "abc1234\n", "")] // it ran
    [InlineData(1, "", "")] // it ran and failed without a word
    [InlineData(128, "", "fatal: not a git repository")] // git's own failure
    [InlineData(-1, "", "git log took over 30 seconds")] // GitRunner's timeout
    [InlineData(-1, "", "An error occurred trying to start process 'git'")] // no git on PATH
    [InlineData(unchecked((int)0xC0000142), "half an answer", "")] // it had begun
    [InlineData(1, "", "fatal: error launching hooks")] // a message that only looks like it
    public void A_process_that_ran_is_not(int code, string output, string error) =>
        Assert.False(StartFailure.Is(code, output, error));
}
