using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

public class MachineTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-machine-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    static readonly DateTime NoonLocal = new(2026, 3, 4, 12, 0, 0, DateTimeKind.Local);
    static readonly DateTimeOffset Noon = new(NoonLocal);

    static Microsoft.Extensions.Time.Testing.FakeTimeProvider ClockAtNoon()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Noon);
        clock.SetLocalTimeZone(TimeZoneInfo.Local);
        return clock;
    }

    static readonly MachineMark Pc = new("pc-1", "DESKTOP-A", "windows"), Pc2 = new("pc-2", "DESKTOP-B", "windows"), Mac = new("mac-1", "STUDIO", "mac");

    [Fact]
    public void This_machine_has_one_id_kept_in_the_instance_folder()
    {
        var env = new FakeEnvironment { MachineName = "DESKTOP-Z" };
        var first = Machines.This(env, _dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance);
        Assert.Equal(first.Id, File.ReadAllText(Path.Combine(_dir, Machines.FileName)).Trim());
        Assert.Equal(first, Machines.This(env, _dir, Darg.Core.Platform.Adapters.DiskFileStore.Instance));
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
        var clock = ClockAtNoon();
        var today = NoonLocal.Date.AddHours(14).AddMinutes(2);
        Assert.Equal("Running on the Mac since 14:02", Machines.RunningOn(Mac, new DateTimeOffset(today), Pc, clock));
        Assert.Null(Machines.RunningOn(Mac, null, Pc, clock));
        Assert.Null(Machines.RunningOn(Pc, Noon, Pc, clock));
        Assert.Null(Machines.RunningOn(null, Noon, Pc, clock));
        var earlier = new DateTimeOffset(today.AddDays(-2));
        Assert.Equal($"Running on the Mac since {earlier:ddd} 14:02", Machines.RunningOn(Mac, earlier, Pc, clock));
    }

    [Fact]
    public void Running_on_takes_today_from_the_clock_it_is_given()
    {
        var since = new DateTimeOffset(new DateTime(2026, 3, 4, 14, 2, 0, DateTimeKind.Local));
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(since.AddHours(1));
        clock.SetLocalTimeZone(TimeZoneInfo.Local);
        Assert.Equal("Running on the Mac since 14:02", Machines.RunningOn(Mac, since, Pc, clock));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal($"Running on the Mac since {since:ddd} 14:02", Machines.RunningOn(Mac, since, Pc, clock));
        Assert.Equal("the Mac", RunningOnMark.Of(Mac, since, Pc, clock)!.Machine);
    }

    [Fact]
    public void The_api_mark_reads_back_as_written()
    {
        var clock = ClockAtNoon();
        var mark = RunningOnMark.Of(Mac, Noon.AddMinutes(-5), Pc, clock)!;
        Assert.Equal("the Mac", mark.Machine);
        Assert.Equal(mark, RunningOnMark.From(JsonNode.Parse(mark.ToJson().ToJsonString())));
        Assert.Null(RunningOnMark.Of(Pc, Noon, Pc, clock));
        var item = new NeedsYouItem(NeedKind.Decision, "proj", "Proj", "Which?", Card: "WOR-0001", RunningOn: mark);
        Assert.Equal(mark, NeedsYouItem.From(item.ToJson())!.RunningOn);
    }

    [Fact]
    public void A_live_agent_whose_changed_record_names_another_machine_is_taken_over()
    {
        var readAt = NoonLocal;
        var live = new ListedAgent("a", Live: true, Updated: readAt.AddMinutes(-5), SavedAt: readAt.AddMinutes(-5));
        var theirs = new AgentRecord { Id = "a", Machine = Mac, TurnStarted = Noon, Updated = readAt.AddSeconds(-1) };
        var changes = StoreFollow.Diff([theirs], [live], readAt, null, Pc);
        Assert.Same(theirs, Assert.Single(changes.TakenOver));
        Assert.Empty(changes.Changed);
        Assert.False(changes.None);
        Assert.True(StoreFollow.Diff([theirs], [live], readAt, null, Mac).None);
        Assert.True(StoreFollow.Diff([theirs], [live with { SavedAt = readAt.AddSeconds(1) }], readAt, null, Pc).None);
    }

    [Fact]
    public void A_record_keeps_its_machine_and_turn_start()
    {
        var store = Path.Combine(_dir, "agents");
        var since = Noon.AddMinutes(-1);
        AgentStore.Save(store, new AgentRecord { Id = "a1", Name = "x", Cwd = _dir, Machine = Mac, TurnStarted = since, Created = NoonLocal, Updated = NoonLocal }, new PathTokens(null, null, null, []));
        var back = AgentStore.List(store, new PathTokens(null, null, null, [])).Single();
        Assert.Equal(Mac, back.Machine);
        Assert.Equal(since, back.TurnStarted);
    }
}
