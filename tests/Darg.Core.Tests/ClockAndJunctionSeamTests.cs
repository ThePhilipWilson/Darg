using Darg.Core.Projects;
using Darg.Core.Projects.Adapters;

namespace Darg.Core.Tests;

public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

public sealed class FakeJunction : IJunction
{
    public List<(string Link, string Target)> Made { get; } = [];

    public bool Succeeds { get; set; } = true;

    public bool Make(string link, string target)
    {
        Made.Add((link, target));
        return Succeeds;
    }
}

public abstract class JunctionContract
{
    protected abstract IJunction Make();

    [Fact]
    public void A_junction_to_a_missing_target_is_refused_without_throwing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "junction-contract-" + Guid.NewGuid().ToString("N"));
        Assert.False(Make().Make(Path.Combine(folder, "link"), Path.Combine(folder, "missing")));
    }
}

public sealed class CmdJunctionContractTests : JunctionContract
{
    protected override IJunction Make() => new CmdJunction();

    [Fact]
    public void A_junction_to_a_folder_is_made_where_Windows_has_one()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "junction-contract-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(target);
        try
        {
            Assert.True(Make().Make(Path.Combine(root, "link"), target));
            Assert.True(Directory.Exists(Path.Combine(root, "link")));
        }
        finally
        {
            if (Directory.Exists(Path.Combine(root, "link"))) Directory.Delete(Path.Combine(root, "link"));
            Directory.Delete(root, true);
        }
    }
}

public sealed class FakeJunctionContractTests : JunctionContract
{
    protected override IJunction Make() => new FakeJunction { Succeeds = false };
}

public sealed class SyncRoundClockTests : SyncTestBase
{
    [Fact]
    public void A_round_stamps_its_state_with_the_clock_the_request_carries()
    {
        var at = new DateTimeOffset(2031, 5, 6, 7, 8, 9, TimeSpan.Zero);

        var r = Pc.Round(q => q with { Clock = new FixedTime(at), NetworkWait = TimeSpan.FromMilliseconds(1) });

        Assert.Equal(at.UtcDateTime, r.State.When.UtcDateTime);
    }
}