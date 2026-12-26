using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public abstract class ProcessProbeContract
{
    protected abstract IProcessProbe Make();

    [Fact] public void The_current_process_is_alive_and_has_a_start_time()
    {
        var p = Make();
        var look = p.Look(p.CurrentId);
        Assert.True(look.Alive);
        Assert.True(look.StartTicks > 0);
    }

    [Fact] public void A_process_that_does_not_exist_is_not_alive()
    {
        Assert.False(Make().Look(int.MaxValue - 1).Alive);
    }
}

public class SystemProcessProbeContract : ProcessProbeContract
{
    protected override IProcessProbe Make() => Darg.Core.Platform.Adapters.SystemProcessProbe.Instance;
}

public class FakeProcessProbeContract : ProcessProbeContract
{
    protected override IProcessProbe Make() => new FakeProcessProbe();
}
