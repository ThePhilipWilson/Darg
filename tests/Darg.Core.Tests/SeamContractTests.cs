using Darg.Core.Platform.Adapters;
using Xunit;

namespace Darg.Core.Tests;

public abstract class ShellOpenContract
{
    protected abstract IShellOpen Make();

    [Theory, InlineData(""), InlineData("   ")]
    public void Nothing_to_open_is_refused_without_throwing(string target) => Assert.False(Make().Open(target));
}

public class SystemShellOpenContract : ShellOpenContract { protected override IShellOpen Make() => new SystemShellOpen(); }
public class FakeShellOpenContract : ShellOpenContract { protected override IShellOpen Make() => new FakeShellOpen(); }

public abstract class ProcessStarterContract
{
    protected abstract IProcessStarter Make();

    [Fact] public void A_program_with_no_name_is_refused_without_throwing() => Assert.False(Make().Launch(new ProcessSpec("")));

    [Fact] public void No_process_has_a_name_nothing_runs_under() => Assert.Empty(Make().PathsOf("darg-no-such-process-0553", -1));
}

public class SystemProcessStarterContract : ProcessStarterContract
{
    protected override IProcessStarter Make() => new SystemProcessStarter();

    [Fact] public void A_program_that_does_not_exist_is_refused_without_throwing() =>
        Assert.False(Make().Launch(new ProcessSpec("darg-no-such-program-0496")));
}

public class FakeProcessStarterContract : ProcessStarterContract { protected override IProcessStarter Make() => new FakeProcessStarter(); }
