using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AGE-0007: what a read of a store folder changes in the list, and which watcher events can change it.</summary>
public class StoreFollowTests
{
    static readonly DateTime T0 = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Local);
    static AgentRecord R(string id, DateTime updated) => new() { Id = id, Updated = updated };

    [Fact]
    public void A_record_not_listed_is_added_a_changed_one_reloaded_and_a_missing_one_removed()
    {
        var read = T0.AddMinutes(10);
        var c = StoreFollow.Diff(
            [R("new", T0), R("same", T0), R("changed", T0.AddMinutes(5))],
            [new("same", false, T0, T0), new("changed", false, T0, T0), new("gone", false, T0, T0)], read);
        Assert.Equal(["new"], c.Added.Select(r => r.Id));
        Assert.Equal(["changed"], c.Changed.Select(r => r.Id));
        Assert.Equal(["gone"], c.Removed);
    }

    [Fact]
    public void A_live_agent_is_never_reloaded_or_removed()
    {
        var c = StoreFollow.Diff([R("live", T0.AddMinutes(5))], [new("live", true, T0, T0), new("live-gone", true, T0, T0)], T0.AddMinutes(10));
        Assert.True(c.None);
    }

    [Fact]
    public void An_agent_saved_or_forgotten_since_the_read_began_is_left_as_it_is()
    {
        var read = T0.AddMinutes(10);
        // its own save asked for after the read began: the read may have missed it, or have an older one
        var c = StoreFollow.Diff([R("older", T0)], [new("older", false, T0.AddMinutes(11), read.AddSeconds(1)), new("unwritten", false, T0, read.AddSeconds(1))], read);
        Assert.True(c.None);
        // forgotten after the read began: the read still has it
        c = StoreFollow.Diff([R("forgotten", T0)], [], read, new Dictionary<string, DateTime> { ["forgotten"] = read.AddSeconds(1) });
        Assert.True(c.None);
        // forgotten before it: a record there now was brought back (a pull), and is listed
        c = StoreFollow.Diff([R("back", T0)], [], read, new Dictionary<string, DateTime> { ["back"] = read.AddSeconds(-1) });
        Assert.Equal(["back"], c.Added.Select(r => r.Id));
    }

    [Fact]
    public void The_same_save_read_back_in_another_kind_is_not_a_change()
    {
        var c = StoreFollow.Diff([R("a", T0.ToUniversalTime())], [new("a", false, T0, T0)], T0.AddMinutes(1));
        Assert.True(c.None);
    }

    [Fact]
    public void Only_a_record_file_or_an_agent_folder_counts_as_a_change()
    {
        var root = Path.Combine(Path.GetTempPath(), "darg-follow-" + Guid.NewGuid().ToString("N")[..8]);
        var agents = Path.Combine(root, "agents");
        var chats = Path.Combine(root, "chats");
        Assert.True(AgentStore.IsRecordChange(agents, Path.Combine(agents, "abc", "agent.json")));
        Assert.True(AgentStore.IsRecordChange(agents, Path.Combine(agents, "abc"))); // the whole folder made or deleted
        Assert.True(AgentStore.IsRecordChange(chats, Path.Combine(chats, "abc", "chat.json")));
        Assert.False(AgentStore.IsRecordChange(agents, Path.Combine(agents, "abc", "agent.json.tmp"))); // a save half written
        Assert.False(AgentStore.IsRecordChange(agents, Path.Combine(agents, "abc", "previews", "p.png")));
        Assert.False(AgentStore.IsRecordChange(agents, Path.Combine(agents, "abc", "session", "agent.json")));
        Assert.False(AgentStore.IsRecordChange(agents, Path.Combine(agents, "abc", "chat.json"))); // not this store's file
        Assert.False(AgentStore.IsRecordChange(agents, Path.Combine(root, "other", "abc", "agent.json")));
    }
}
