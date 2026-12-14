using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>PER-0007: what a change in <c>synced/</c> is to the app, and the watcher that reports it once the folder is still.</summary>
public class SyncedWatchTests
{
    [Theory]
    [InlineData("settings.json", SyncedKind.Settings)]
    [InlineData("Settings.JSON", SyncedKind.Settings)]
    [InlineData("profiles.md", SyncedKind.Profiles)]
    [InlineData("ntfy.json", SyncedKind.Ntfy)]
    [InlineData("projects.json", SyncedKind.Projects)]
    [InlineData("last-open.json", SyncedKind.LastOpen)]
    [InlineData("flows", SyncedKind.Flows)]
    [InlineData("flows/solo.md", SyncedKind.Flows)]
    [InlineData(@"flows\solo.md", SyncedKind.Flows)]
    [InlineData("flows/.starters", SyncedKind.Flows)]
    public void A_settings_file_is_its_kind(string path, SyncedKind kind) => Assert.Equal(kind, SyncedWatch.KindOf(path));

    [Theory]
    [InlineData("settings.mine.json")]
    [InlineData("settings.mine.2.json")]
    [InlineData("flows/solo.mine.md")]
    [InlineData("ntfy.json.incoming")]
    [InlineData("settings.json.tmp")]
    [InlineData("settings.json~")]
    [InlineData(".git/index")]
    [InlineData(".git")]
    [InlineData(@".git\refs\heads\main")]
    [InlineData("chats/abc/chat.json")]
    [InlineData("previews/x.png")]
    [InlineData("notes.txt")]
    [InlineData("sync/conflicts.json")]
    [InlineData("")]
    public void Anything_else_is_nothing(string path) => Assert.Null(SyncedWatch.KindOf(path));

    [Fact]
    public async Task A_burst_raised_by_hand_is_reported_once_and_a_lost_watch_reports_every_kind()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-syncedwatch-fake-" + Guid.NewGuid().ToString("N"), "synced");
        var fake = new FakeFileWatch();
        var reports = new System.Collections.Concurrent.ConcurrentQueue<IReadOnlySet<SyncedKind>>();
        try
        {
            using var watch = new SyncedWatch(folder, reports.Enqueue, fake);
            Assert.True(watch.Watching);

            fake.Raise(FileChangeKind.Changed, Path.Combine(folder, "last-open.json"));
            fake.Raise(FileChangeKind.Created, Path.Combine(folder, "settings.json"));
            fake.Raise(FileChangeKind.Renamed, Path.Combine(folder, "ntfy.json"), Path.Combine(folder, "ntfy.json.tmp"));
            fake.Raise(FileChangeKind.Changed, Path.Combine(folder, "settings.mine.json"));
            await Until(() => !reports.IsEmpty);
            Assert.Equal(new HashSet<SyncedKind> { SyncedKind.Settings, SyncedKind.Ntfy }, reports.Single().ToHashSet());

            fake.Lose();
            await Until(() => reports.Count == 2);
            Assert.Equal(Enum.GetValues<SyncedKind>().Where(k => k != SyncedKind.LastOpen).ToHashSet(), reports.Last().ToHashSet());
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(folder)!, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_folder_that_cannot_be_watched_says_so()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-syncedwatch-no-" + Guid.NewGuid().ToString("N"));
        var fake = new FakeFileWatch();
        fake.Unwatchable.Add(folder);
        try { using var watch = new SyncedWatch(folder, _ => { }, fake); Assert.False(watch.Watching); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(done(), "the report never came");
    }
    [Fact]
    public async Task A_burst_of_changes_is_reported_once_with_every_kind_and_last_open_is_not()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-syncedwatch-" + Guid.NewGuid().ToString("N"), "synced");
        var reports = new System.Collections.Concurrent.ConcurrentQueue<IReadOnlySet<SyncedKind>>();
        try
        {
            using (var watch = new SyncedWatch(folder, reports.Enqueue, new DiskFileWatch()))
            {
                Assert.True(watch.Watching);
                Assert.True(Directory.Exists(folder), "the folder is made so a first pull is seen");

                File.WriteAllText(Path.Combine(folder, "last-open.json"), "{}");
                await Task.Delay(SyncedWatch.Quiet + TimeSpan.FromMilliseconds(600));
                Assert.Empty(reports);

                File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
                Directory.CreateDirectory(Path.Combine(folder, "flows"));
                File.WriteAllText(Path.Combine(folder, "flows", "a.md"), "# A");
                File.WriteAllText(Path.Combine(folder, "ntfy.json"), "{}");
                File.WriteAllText(Path.Combine(folder, "settings.mine.json"), "{}");
                var until = DateTime.UtcNow.AddSeconds(10);
                while (reports.IsEmpty && DateTime.UtcNow < until) await Task.Delay(50);
                await Task.Delay(SyncedWatch.Quiet + TimeSpan.FromMilliseconds(300));
                var all = reports.SelectMany(r => r).ToHashSet();
                Assert.Equal(new HashSet<SyncedKind> { SyncedKind.Settings, SyncedKind.Flows, SyncedKind.Ntfy }, all);
                Assert.Single(reports);
            }
            var before = reports.Count;
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{ }");
            await Task.Delay(SyncedWatch.Quiet + TimeSpan.FromMilliseconds(400));
            Assert.Equal(before, reports.Count); // disposed: nothing more
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(folder)!, true); } catch (IOException) { }
        }
    }
}
