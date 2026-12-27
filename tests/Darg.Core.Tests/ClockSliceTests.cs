using Darg.Core.Platform.Adapters;
using Microsoft.Extensions.Time.Testing;

namespace Darg.Core.Tests;

// WOR-0545: four more clock reads (DateTime.Now / DateTimeOffset.Now) now take a TimeProvider, defaulting to the system's.
public sealed class ClockSliceTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-clock545-" + Guid.NewGuid().ToString("N"));
    public ClockSliceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    static FakeTimeProvider At(int hour)
    {
        var t = new FakeTimeProvider(new DateTimeOffset(2026, 3, 4, hour, 5, 6, TimeSpan.Zero));
        t.SetLocalTimeZone(TimeZoneInfo.Utc);
        return t;
    }

    [Fact]
    public void A_picture_name_takes_the_given_clock()
    {
        Assert.StartsWith("20260304-070506-", AgentPictures.NewName(At(7)));
        Assert.EndsWith(".png", AgentPictures.NewName(TimeProvider.System));
    }

    [Fact]
    public void Carrying_on_is_stamped_by_the_given_clock()
    {
        var run = RunningAgents.Start(_dir, DiskFileStore.Instance);
        var entry = new RunningEntry
        {
            Id = "a", Project = "proj", ProjectName = "Proj", Name = "a work", Card = "WOR-0001", Purpose = "work", Session = "s",
            Cwd = "D:/repo", Prompt = "x", Since = DateTimeOffset.UnixEpoch,
            Record = new AgentRecord { Id = "a", Name = "a work", Cwd = "D:/repo", CardId = "WOR-0001", SessionId = "s", Items = [new() { Kind = "user", Text = "x" }] },
        };
        run.Running(entry);
        run.Flush();
        var next = RunningAgents.Start(_dir, DiskFileStore.Instance);
        Assert.True(next.CarriedOn("proj", "a", clock: At(9)));
        Assert.Equal(At(9).GetLocalNow(), Assert.Single(next.WasRunning("proj")).CarriedOn);
    }

    [Fact]
    public void A_removal_is_stamped_by_the_given_clock()
    {
        var instance = Path.Combine(_dir, "inst");
        var config = new InstanceConfig { Projects = [new() { Id = "alpha", Name = "Alpha", Boards = Path.Combine(_dir, "nowhere", "tasks") }] };
        SyncedProjects.Write(config, instance, DiskFileStore.Instance, machine: "PC");
        config.Projects.Clear();
        SyncedProjects.Write(config, instance, DiskFileStore.Instance, removeEverywhere: ["alpha"], machine: "PC", clock: At(11));
        Assert.Equal(At(11).GetLocalNow(), Assert.Single(SyncedProjects.Read(instance, DiskFileStore.Instance)!.Removed).When);
    }

    [Fact]
    public void An_archive_name_clash_is_broken_by_the_given_clock()
    {
        var reports = Path.Combine(_dir, "reports");
        Directory.CreateDirectory(Path.Combine(reports, "archive"));
        var card = new Card("WOR-0200", "Do the thing", "For Human Attention", "", "Task", [], "c.md", "d");
        var cardFile = Path.Combine(_dir, "c.md");
        File.WriteAllText(cardFile, "# WOR-0200: Do the thing\n\n- **Status:** For Human Attention\n\n## Description\n\nd\n");
        Assert.NotNull(DecisionReport.Write(DiskFileStore.Instance, reports, card, cardFile, "", new DateTime(2026, 11, 17, 11, 0, 0), TimeSpan.FromMinutes(2)));
        var name = Path.GetFileName(ReportStore.List(reports, DiskFileStore.Instance).Single().File);
        File.WriteAllText(Path.Combine(reports, "archive", name), "taken");

        DecisionReport.Archive(DiskFileStore.Instance, reports, card.Id, At(7));
        Assert.True(File.Exists(Path.Combine(reports, "archive", "070506000-" + name)));
    }

    [Fact]
    public void A_renumber_is_dated_and_remembered_by_the_given_clock()
    {
        var boards = Path.Combine(_dir, "tasks");
        BoardStore.CreateBoard(DiskFileStore.Instance, boards, "Main", ["To Do", "Done"], "T");
        var file = Path.Combine(boards, "Main", "items", "T-0009 - clocked.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "# T-0009: clocked\n\n- **Status:** Backlog\n- **Type:** Task\n- **Done:**\n\n## Description\n\nx\n");
        var clock = At(9);
        var done = CardRenumber.ApplyOne(DiskFileStore.Instance, file, "T-0010", clock: clock);
        Assert.Contains("- **Renumbered from:** T-0009 (2026-03-04)", File.ReadAllText(done.File));
        Assert.Equal("T-0009", CardRenumber.OldIdOf("T-0010", clock));
        clock.Advance(TimeSpan.FromDays(2));
        Assert.Null(CardRenumber.OldIdOf("T-0010", clock));
    }}
