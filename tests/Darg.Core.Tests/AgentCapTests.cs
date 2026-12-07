using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0245: a project's cap on agents at work at once, and how a waiting agent is shown.</summary>
public class AgentCapTests
{
    [Fact]
    public void A_new_agent_waits_once_the_cap_is_reached_or_others_already_wait()
    {
        Assert.False(AgentCap.MustWait(null, 10, 0)); // no cap
        Assert.False(AgentCap.MustWait(0, 10, 0)); // 0 is no cap too
        Assert.False(AgentCap.MustWait(2, 1, 0));
        Assert.True(AgentCap.MustWait(2, 2, 0));
        Assert.True(AgentCap.MustWait(2, 3, 0)); // over it (a message to one already started isn't held)
        Assert.True(AgentCap.MustWait(2, 0, 1)); // room, but one asked for earlier waits: it goes first
    }

    [Fact]
    public void Room_is_the_cap_less_what_is_at_work()
    {
        Assert.Equal(int.MaxValue, AgentCap.Free(null, 4));
        Assert.Equal(2, AgentCap.Free(3, 1));
        Assert.Equal(0, AgentCap.Free(3, 5));
    }

    [Fact]
    public void Setups_box_reads_a_number_over_nought_and_anything_else_as_no_limit()
    {
        Assert.Equal(3, AgentCap.Parse(" 3 "));
        Assert.Null(AgentCap.Parse(""));
        Assert.Null(AgentCap.Parse("0"));
        Assert.Null(AgentCap.Parse("-2"));
        Assert.Null(AgentCap.Parse("lots"));
        Assert.Equal("", AgentCap.Render(null));
        Assert.Equal("", AgentCap.Render(0));
        Assert.Equal("4", AgentCap.Render(4));
    }

    [Fact]
    public void A_waiting_agent_says_its_place_in_line_and_why()
    {
        Assert.Equal("waiting to start · 1st in line", AgentCap.State(1));
        Assert.Equal("waiting to start · 2nd in line", AgentCap.State(2));
        Assert.Equal("waiting to start · 3rd in line", AgentCap.State(3));
        Assert.Equal("waiting to start · 11th in line", AgentCap.State(11));
        Assert.Equal("waiting to start · 22nd in line", AgentCap.State(22));
        Assert.Equal("waiting to start", AgentCap.State(0));
        Assert.Contains("1 of this project's agents is at work", AgentCap.Why(1, 1));
        Assert.Contains("most at once is 1", AgentCap.Why(1, 1));
    }

    [Fact]
    public void A_card_whose_agent_waits_sorts_into_its_own_sub_column()
    {
        Assert.Equal(CardState.Waiting, CardStates.Of(false, false, false, qaRunning: true, false, blocked: true, agentWaiting: true));
        Assert.Equal(CardState.Ready, CardStates.Of(false, false, false, false, false, false, agentWaiting: false));
        Assert.Equal("Waiting to start", CardStates.Label(CardState.Waiting));
    }
}

/// <summary>WOR-0278: the free-space warning and hold, with a fake reading.</summary>
public class DiskSpaceTests : IDisposable
{
    readonly Func<string, long?> _was = DiskSpace.Reader;
    public void Dispose() => DiskSpace.Reader = _was;
    const long Gb = DiskSpace.Gb;

    [Theory]
    [InlineData(50, false, false)]
    [InlineData(20, false, false)]
    [InlineData(19, true, false)]
    [InlineData(5, true, false)]
    [InlineData(4, true, true)]
    [InlineData(0, true, true)]
    public void Warns_under_20_GB_and_holds_under_5(long gb, bool warns, bool holds)
    {
        var line = DiskSpace.Line("D:/", gb * Gb);
        Assert.Equal(warns, line.Length > 0);
        if (warns) Assert.Contains("D:", line);
        Assert.Equal(holds, DiskSpace.Holds(gb * Gb));
    }

    [Fact]
    public void Unknown_space_neither_warns_nor_holds()
    {
        Assert.Equal("", DiskSpace.Line("D:/", null));
        Assert.False(DiskSpace.Holds(null));
    }

    [Fact]
    public void The_fullest_of_the_drives_counts()
    {
        DiskSpace.Reader = p => p.Contains("data") ? 3 * Gb : 100 * Gb;
        var low = DiskSpace.Lowest([Path.GetFullPath("repo"), Path.GetFullPath("data"), ""]);
        Assert.Equal(3 * Gb, low!.Value.Free);
        DiskSpace.Reader = _ => null;
        Assert.Null(DiskSpace.Lowest([Path.GetFullPath("repo")]));
    }
}


public class MemoryChargeTests
{
    [Fact]
    public void Holds_only_above_the_threshold_and_never_at_zero_or_without_a_reading()
    {
        var was = MemoryCharge.HoldAbovePercent;
        try
        {
            MemoryCharge.HoldAbovePercent = 85;
            Assert.True(MemoryCharge.Holds(86));
            Assert.False(MemoryCharge.Holds(85));
            Assert.False(MemoryCharge.Holds(null));
            MemoryCharge.HoldAbovePercent = 0;
            Assert.False(MemoryCharge.Holds(99));
        }
        finally { MemoryCharge.HoldAbovePercent = was; }
    }

    [Fact]
    public void The_setting_defaults_to_85_saves_and_loads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mem-" + Guid.NewGuid().ToString("N"));
        var was = MemoryCharge.HoldAbovePercent;
        try
        {
            Assert.Equal(85, new AppSettings().MemoryHoldPercent);
            Assert.Null(MemoryCharge.Set(70, dir));
            Assert.Equal(70, AppSettings.Load(dir).MemoryHoldPercent);
            Assert.Null(MemoryCharge.Set(500, dir)); // brought inside
            Assert.Equal(100, MemoryCharge.HoldAbovePercent);
        }
        finally { MemoryCharge.HoldAbovePercent = was; if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}


/// <summary>WOR-0332: the instance's cap over every project's agents, in synced/settings.json.</summary>
public class InstanceCapTests
{
    [Fact]
    public void The_setting_defaults_to_15_saves_loads_and_0_is_no_limit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cap-" + Guid.NewGuid().ToString("N"));
        var was = AgentCap.InstanceMax;
        try
        {
            Assert.Equal(15, new AppSettings().MaxAgentsAtWork);
            Assert.Null(AgentCap.SetInstance(2, dir));
            Assert.Equal(2, AppSettings.Load(dir).MaxAgentsAtWork);
            Assert.Equal(2, AgentCap.InstanceMax);
            Assert.False(AgentCap.InstanceFull(1));
            Assert.True(AgentCap.InstanceFull(2));
            Assert.Contains("instance's most at once is 2", AgentCap.WhyInstance(2));
            AgentCap.InstanceMax = 15;
            AgentCap.LoadInstance(dir);
            Assert.Equal(2, AgentCap.InstanceMax);
            Assert.Null(AgentCap.SetInstance(-3, dir)); // brought to 0: no limit
            Assert.Equal(0, AgentCap.InstanceMax);
            Assert.False(AgentCap.InstanceFull(500));
            Assert.StartsWith("No limit", AgentCap.InstanceWords(0));
        }
        finally { AgentCap.InstanceMax = was; if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
