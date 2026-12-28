#pragma warning disable RS0030, SEAM001 // contract test of IFileWatch, run against the real file watcher and the fake
using Darg.Core;

namespace Darg.Core.Tests;

public abstract class FileWatchContract : IDisposable
{
    protected readonly string Folder = Path.Combine(Path.GetTempPath(), "darg-filewatch-" + Guid.NewGuid().ToString("N"));
    protected abstract IFileWatch Make();
    protected abstract void Cause(FileChangeKind kind, string path);

    protected FileWatchContract() => Directory.CreateDirectory(Folder);

    public void Dispose() { try { Directory.Delete(Folder, true); } catch (IOException) { } }

    static async Task<bool> Got(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(20);
        return done();
    }

    [Fact]
    public async Task A_new_file_in_the_folder_is_reported_with_its_path()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<FileChange>();
        using var w = Make().Watch(Folder);
        w.Changed += seen.Enqueue;
        var p = Path.Combine(Folder, "a.md");
        Cause(FileChangeKind.Created, p);
        Assert.True(await Got(() => seen.Any(c => c.Path == p)));
    }

    [Fact]
    public async Task A_filter_leaves_out_other_names_and_a_pattern_matches_by_extension()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<FileChange>();
        using var w = Make().Watch(Folder, "*.md");
        w.Changed += seen.Enqueue;
        Cause(FileChangeKind.Created, Path.Combine(Folder, "a.txt"));
        var md = Path.Combine(Folder, "b.md");
        Cause(FileChangeKind.Created, md);
        Assert.True(await Got(() => seen.Any(c => c.Path == md)));
        Assert.DoesNotContain(seen, c => c.Path.EndsWith(".txt"));
    }

    [Fact]
    public async Task A_subfolder_is_watched_only_when_asked()
    {
        Directory.CreateDirectory(Path.Combine(Folder, "sub"));
        var flat = new System.Collections.Concurrent.ConcurrentQueue<FileChange>();
        var deep = new System.Collections.Concurrent.ConcurrentQueue<FileChange>();
        using var a = Make().Watch(Folder);
        using var b = Make().Watch(Folder, "*", subfolders: true);
        a.Changed += flat.Enqueue;
        b.Changed += deep.Enqueue;
        var inner = Path.Combine(Folder, "sub", "x.md");
        Cause(FileChangeKind.Created, inner);
        Assert.True(await Got(() => deep.Any(c => c.Path == inner)));
        await Task.Delay(200);
        Assert.DoesNotContain(flat, c => c.Path == inner);
    }

    [Fact]
    public async Task A_disposed_watch_reports_nothing_more()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<FileChange>();
        var w = Make().Watch(Folder);
        w.Changed += seen.Enqueue;
        w.Dispose();
        Cause(FileChangeKind.Created, Path.Combine(Folder, "late.md"));
        await Task.Delay(300);
        Assert.Empty(seen);
    }

    [Fact]
    public void A_folder_that_is_not_there_cannot_be_watched() =>
        Assert.ThrowsAny<Exception>(() => Make().Watch(Path.Combine(Folder, "nope", "deeper")));
}

public class DiskFileWatchContractTests : FileWatchContract
{
    protected override IFileWatch Make() => new DiskFileWatch();

    protected override void Cause(FileChangeKind kind, string path)
    {
        switch (kind)
        {
            case FileChangeKind.Created or FileChangeKind.Changed: File.WriteAllText(path, "x"); break;
            case FileChangeKind.Deleted: File.Delete(path); break;
            default: throw new NotSupportedException();
        }
    }
}

public class FakeFileWatchContractTests : FileWatchContract
{
    readonly FakeFileWatch _fake = new();
    protected override IFileWatch Make()
    {
        _fake.Unwatchable.Add(Path.Combine(Folder, "nope", "deeper"));
        return _fake;
    }
    protected override void Cause(FileChangeKind kind, string path) => _fake.Raise(kind, path);
}
