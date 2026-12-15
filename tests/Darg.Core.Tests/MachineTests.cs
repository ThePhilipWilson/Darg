using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>AGE-0006: the machine a saved agent ran on, kept in its record and said as "the PC" or "the Mac".</summary>
public class MachineTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-machine-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    static readonly MachineMark Pc = new("pc-1", "DESKTOP-A", "windows"), Pc2 = new("pc-2", "DESKTOP-B", "windows"), Mac = new("mac-1", "STUDIO", "mac");

    [Fact]
    public void This_machine_has_one_id_kept_in_the_instance_folder()
    {
        var env = new FakeEnvironment { MachineName = "DESKTOP-Z" };
        var first = Machines.This(env, _dir);
        Assert.Equal(first.Id, File.ReadAllText(Path.Combine(_dir, Machines.FileName)).Trim());
        Assert.Equal(first, Machines.This(env, _dir));
        Assert.Equal("DESKTOP-Z", first.Name);
        Assert.Equal(Machines.Os, first.Os);
    }

    [Fact]
    public void A_machine_is_said_by_its_kind_with_its_name_when_both_run_the_same_system()
    {
        Assert.Equal("the Mac", Machines.Label(Mac, Pc));
        Assert.Equal("the PC", Machines.Label(Pc, Mac));
        Assert.Equal("the PC (DESKTOP-B)", Machines.Label(Pc2, Pc));
        Assert.Equal("the Linux machine", Machines.Label(new("l", "box", "linux"), Mac));
    }

    [Fact]
    public void Running_on_says_where_only_for_another_machine_mid_turn()
    {
        var today = DateTimeOffset.Now.Date.AddHours(14).AddMinutes(2);
        Assert.Equal("Running on the Mac since 14:02", Machines.RunningOn(Mac, new DateTimeOffset(today), Pc));
        Assert.Null(Machines.RunningOn(Mac, null, Pc)); // between turns: free
        Assert.Null(Machines.RunningOn(Pc, DateTimeOffset.Now, Pc)); // this machine's own
        Assert.Null(Machines.RunningOn(null, DateTimeOffset.Now, Pc)); // a record from before machines were marked
        var earlier = new DateTimeOffset(today.AddDays(-2));
        Assert.Equal($"Running on the Mac since {earlier:ddd} 14:02", Machines.RunningOn(Mac, earlier, Pc));
    }

    [Fact]
    public void The_api_mark_reads_back_as_written()
    {
        var mark = RunningOnMark.Of(Mac, DateTimeOffset.Now.AddMinutes(-5), Pc)!;
        Assert.Equal("the Mac", mark.Machine);
        Assert.Equal(mark, RunningOnMark.From(JsonNode.Parse(mark.ToJson().ToJsonString())));
        Assert.Null(RunningOnMark.Of(Pc, DateTimeOffset.Now, Pc));
        var item = new NeedsYouItem(NeedKind.Decision, "proj", "Proj", "Which?", Card: "WOR-0001", RunningOn: mark);
        Assert.Equal(mark, NeedsYouItem.From(item.ToJson())!.RunningOn);
    }

    [Fact]
    public void A_live_agent_whose_changed_record_names_another_machine_is_taken_over()
    {
        var readAt = DateTime.Now;
        var live = new ListedAgent("a", Live: true, Updated: readAt.AddMinutes(-5), SavedAt: readAt.AddMinutes(-5));
        var theirs = new AgentRecord { Id = "a", Machine = Mac, TurnStarted = DateTimeOffset.Now, Updated = readAt.AddSeconds(-1) };
        var changes = StoreFollow.Diff([theirs], [live], readAt, null, Pc);
        Assert.Same(theirs, Assert.Single(changes.TakenOver));
        Assert.Empty(changes.Changed);
        Assert.False(changes.None);
        // still this machine's: a live agent's record is left alone, as before
        Assert.True(StoreFollow.Diff([theirs], [live], readAt, null, Mac).None);
        // its own save landing after the read began: not news
        Assert.True(StoreFollow.Diff([theirs], [live with { SavedAt = readAt.AddSeconds(1) }], readAt, null, Pc).None);
    }

    [Fact]
    public void A_record_keeps_its_machine_and_turn_start()
    {
        var store = Path.Combine(_dir, "agents");
        var since = DateTimeOffset.Now.AddMinutes(-1);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Name = "x", Cwd = _dir, Machine = Mac, TurnStarted = since, Created = DateTime.Now, Updated = DateTime.Now }, new PathTokens(null, null, null, []));
        var back = AgentStore.List(store, new PathTokens(null, null, null, [])).Single();
        Assert.Equal(Mac, back.Machine);
        Assert.Equal(since, back.TurnStarted);
    }
}
