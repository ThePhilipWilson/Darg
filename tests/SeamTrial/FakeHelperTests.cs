using System.Diagnostics;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace SeamTrial;

// What a seam looks like with the two test-side helpers: a class that takes TimeProvider and IFileSystem,
// tested with FakeTimeProvider and MockFileSystem, no disk, no wait.
public sealed class Stamper(TimeProvider clock, IFileSystem fs)
{
    public void Touch(string path) => fs.File.WriteAllText(path, clock.GetUtcNow().ToString("O"));
    public bool Stale(string path, TimeSpan age) => !fs.File.Exists(path) || clock.GetUtcNow() - fs.File.GetLastWriteTimeUtc(path) > age;
}

public class FakeHelperTests
{
    [Fact]
    public void FakeTimeProvider_and_MockFileSystem_run_a_seam_without_disk_or_waiting()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var fs = new MockFileSystem();
        var s = new Stamper(clock, fs);
        Assert.True(s.Stale(@"C:\x\a.txt", TimeSpan.FromMinutes(5)));      // missing counts as stale
        fs.AddFile(@"C:\x\a.txt", new MockFileData("old") { LastWriteTime = clock.GetUtcNow() });
        Assert.False(s.Stale(@"C:\x\a.txt", TimeSpan.FromMinutes(5)));
        clock.Advance(TimeSpan.FromMinutes(6));                            // six minutes pass at once
        Assert.True(s.Stale(@"C:\x\a.txt", TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void FakeTimeProvider_timers_fire_when_advanced()
    {
        var clock = new FakeTimeProvider();
        var ticks = 0;
        using var timer = clock.CreateTimer(_ => ticks++, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(10, ticks);
    }

    [Fact]
    public async Task FakeTimeProvider_Delay_completes_on_advance()
    {
        var clock = new FakeTimeProvider();
        var d = Task.Delay(TimeSpan.FromHours(1), clock);
        Assert.False(d.IsCompleted);
        clock.Advance(TimeSpan.FromHours(1));
        await d;
    }

    // The fake can drift from the real thing: the same case against both is the contract test the standards ask for.
    public static IEnumerable<object[]> Systems()
    {
        yield return [new MockFileSystem()];
        yield return [new FileSystem()];
    }

    [Theory]
    [MemberData(nameof(Systems))]
    public void Contract_missing_file_does_not_exist_and_write_then_read_round_trips(IFileSystem fs)
    {
        var dir = fs is MockFileSystem ? @"C:\contract" : Path.Combine(Path.GetTempPath(), "seam-contract-" + Guid.NewGuid().ToString("N"));
        fs.Directory.CreateDirectory(dir);
        try
        {
            var p = fs.Path.Combine(dir, "a.txt");
            Assert.False(fs.File.Exists(p));
            fs.File.WriteAllText(p, "hi");
            Assert.Equal("hi", fs.File.ReadAllText(p));
            Assert.Throws<FileNotFoundException>(() => fs.File.ReadAllText(fs.Path.Combine(dir, "none.txt")));
        }
        finally { if (fs is FileSystem) fs.Directory.Delete(dir, true); }
    }
}
