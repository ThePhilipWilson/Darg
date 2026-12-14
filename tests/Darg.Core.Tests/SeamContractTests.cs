using Darg.Core.Platform.Adapters;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>What every <see cref="IShellOpen"/> promises, run against the real adapter and the fake so the fake can't drift
/// (WOR-0496). Nothing here opens a real file: the cases are the ones a click on nothing makes.</summary>
public abstract class ShellOpenContract
{
    protected abstract IShellOpen Make();

    [Theory, InlineData(""), InlineData("   ")]
    public void Nothing_to_open_is_refused_without_throwing(string target) => Assert.False(Make().Open(target));
}

public class SystemShellOpenContract : ShellOpenContract { protected override IShellOpen Make() => new SystemShellOpen(); }
public class FakeShellOpenContract : ShellOpenContract { protected override IShellOpen Make() => new FakeShellOpen(); }

/// <summary>The promises of <see cref="IProcessStarter"/>, against the real adapter and the fake.</summary>
public abstract class ProcessStarterContract
{
    protected abstract IProcessStarter Make();

    [Fact] public void A_program_with_no_name_is_refused_without_throwing() => Assert.False(Make().Launch(new ProcessSpec("")));
}

public class SystemProcessStarterContract : ProcessStarterContract
{
    protected override IProcessStarter Make() => new SystemProcessStarter();

    /// <summary>Only the real one knows what is installed.</summary>
    [Fact] public void A_program_that_does_not_exist_is_refused_without_throwing() =>
        Assert.False(Make().Launch(new ProcessSpec("darg-no-such-program-0496")));
}

public class FakeProcessStarterContract : ProcessStarterContract { protected override IProcessStarter Make() => new FakeProcessStarter(); }
