using Darg.Core;

namespace Darg.Core.Tests;

public class StartFailureTests
{
    [Theory]
    [InlineData(unchecked((int)0xC000012D), "", "")]
    [InlineData(unchecked((int)0xC0000142), "", "")]
    [InlineData(unchecked((int)0xC0000017), "", " \n")]
    [InlineData(1, "", "error launching git: The paging file is too small for this operation to complete.\n")]
    [InlineData(1, "", "error launching git: Not enough memory resources are available to process this command.\r\n")]
    public void A_start_Windows_refused_is_one(int code, string output, string error) =>
        Assert.True(StartFailure.Is(code, output, error));

    [Theory]
    [InlineData(0, "abc1234\n", "")]
    [InlineData(1, "", "")]
    [InlineData(128, "", "fatal: not a git repository")]
    [InlineData(-1, "", "git log took over 30 seconds")]
    [InlineData(-1, "", "An error occurred trying to start process 'git'")]
    [InlineData(unchecked((int)0xC0000142), "half an answer", "")]
    [InlineData(1, "", "fatal: error launching hooks")]
    public void A_process_that_ran_is_not(int code, string output, string error) =>
        Assert.False(StartFailure.Is(code, output, error));
}
