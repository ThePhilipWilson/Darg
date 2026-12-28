#pragma warning disable RS0030, SEAM001 // contract test of IFileStore, run against the real disk adapter and the in-memory fake
using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public abstract class FileStoreContract : IDisposable
{
    protected abstract IFileStore Make();
    protected string Root = Path.Combine(Path.GetTempPath(), "darg-filestore-" + Guid.NewGuid().ToString("N"));
    string P(params string[] parts) => Path.Combine([Root, .. parts]);

    public virtual void Dispose() { }

    [Fact] public void A_missing_folder_has_no_time_size_or_rename()
    {
        var f = Make();
        Assert.Equal(DateTime.MinValue, f.FolderWriteUtc(P("none")));
        Assert.Equal(DateTime.MinValue, f.LatestWriteUtc(P("none")));
        Assert.Equal(0, f.TreeBytes(P("none")));
        Assert.False(f.TryRenameFolder(P("none"), P("other")));
        Assert.True(f.ForceDeleteTree(P("none")));
    }

    [Fact] public void A_file_and_a_folder_both_have_a_utc_write_time()
    {
        var f = Make();
        f.WriteAllText(P("d", "a.txt"), "x");
        var near = DateTime.UtcNow;
        Assert.InRange(f.LastWriteUtc(P("d", "a.txt")), near.AddMinutes(-5), near.AddMinutes(5));
        Assert.InRange(f.LastWriteUtc(P("d")), near.AddMinutes(-5), near.AddMinutes(5));
    }

    [Fact] public void A_folder_renames_with_its_files_and_back()
    {
        var f = Make();
        f.WriteAllText(P("t", "sub", "a.txt"), "abc");
        Assert.True(f.TryRenameFolder(P("t"), P("t2")));
        Assert.False(f.DirectoryExists(P("t")));
        Assert.Equal("abc", f.ReadAllText(P("t2", "sub", "a.txt")));
        Assert.True(f.TryRenameFolder(P("t2"), P("t")));
        Assert.Equal("abc", f.ReadAllText(P("t", "sub", "a.txt")));
    }

    [Fact] public void A_plain_folder_is_no_link_and_a_link_is_refused_onto_a_path_that_is_there()
    {
        var f = Make();
        f.WriteAllText(P("plain", "a.txt"), "1");
        Assert.False(f.IsLink(P("plain")));
        Assert.False(f.TryLink(P("plain"), P("elsewhere")));
        Assert.False(f.IsLink(P("plain")));
        if (f.TryLink(P("ln"), P("plain"))) Assert.True(f.IsLink(P("ln")));
    }

    [Fact] public void A_rename_onto_a_folder_that_is_there_is_refused()
    {
        var f = Make();
        f.WriteAllText(P("one", "a.txt"), "1");
        f.WriteAllText(P("two", "b.txt"), "2");
        Assert.False(f.TryRenameFolder(P("one"), P("two")));
        Assert.True(f.Exists(P("one", "a.txt")));
    }

    [Fact] public void The_size_of_a_tree_adds_its_files_and_the_latest_write_is_not_before_the_folders()
    {
        var f = Make();
        f.WriteAllText(P("s", "a.txt"), "abcd");
        f.WriteAllText(P("s", "deep", "b.txt"), "ef");
        Assert.Equal(6, f.TreeBytes(P("s")));
        Assert.True(f.LatestWriteUtc(P("s")) >= f.FolderWriteUtc(P("s")));
        Assert.True(f.FolderWriteUtc(P("s")) > DateTime.UtcNow.AddHours(-1));
    }

    [Fact] public void A_forced_delete_takes_the_whole_tree_and_says_so()
    {
        var f = Make();
        f.WriteAllText(P("g", "sub", "a.txt"), "x");
        Assert.True(f.ForceDeleteTree(P("g")));
        Assert.False(f.DirectoryExists(P("g")));
    }

    [Fact] public void A_missing_file_and_folder_are_not_there()
    {
        var f = Make();
        Assert.False(f.Exists(P("none.md")));
        Assert.False(f.DirectoryExists(P("none")));
        Assert.Empty(f.Files(P("none")));
        Assert.Empty(f.Folders(P("none")));
    }

    [Fact] public void Reading_a_missing_file_throws()
    {
        Assert.ThrowsAny<IOException>(() => Make().ReadAllText(P("none.md")));
    }

    [Fact] public void Written_text_is_read_back_and_its_folder_made()
    {
        var f = Make();
        f.WriteAllText(P("a", "b", "x.md"), "hello\nthere");
        Assert.True(f.Exists(P("a", "b", "x.md")));
        Assert.True(f.DirectoryExists(P("a", "b")));
        Assert.Equal("hello\nthere", f.ReadAllText(P("a", "b", "x.md")));
    }

    [Fact] public void Written_lines_are_read_back_as_lines()
    {
        var f = Make();
        f.WriteAllLines(P("l.txt"), ["one", "two"]);
        Assert.Equal(["one", "two"], f.ReadAllLines(P("l.txt")));
    }

    [Fact] public void Appended_text_makes_the_file_and_its_folder_then_adds_to_it()
    {
        var f = Make();
        f.AppendAllText(P("n", "log.txt"), "a");
        f.AppendAllText(P("n", "log.txt"), "b");
        Assert.Equal("ab", f.ReadAllText(P("n", "log.txt")));
    }

    [Fact] public void Files_lists_by_pattern_and_depth()
    {
        var f = Make();
        f.WriteAllText(P("d", "a.md"), "");
        f.WriteAllText(P("d", "b.txt"), "");
        f.WriteAllText(P("d", "sub", "c.md"), "");
        Assert.Equal([P("d", "a.md")], f.Files(P("d"), "*.md"));
        Assert.Equal(2, f.Files(P("d"), "*.md", recursive: true).Count);
        Assert.Equal(2, f.Files(P("d")).Count);
    }

    [Fact] public void Folders_lists_the_folders_directly_inside()
    {
        var f = Make();
        f.WriteAllText(P("d", "one", "a.md"), "");
        f.CreateDirectory(P("d", "two"));
        Assert.Equal([P("d", "one"), P("d", "two")], f.Folders(P("d")).OrderBy(x => x).ToList());
    }

    [Fact] public void Move_overwrites_only_when_told_to()
    {
        var f = Make();
        f.WriteAllText(P("from.md"), "new");
        f.WriteAllText(P("to.md"), "old");
        Assert.ThrowsAny<IOException>(() => f.Move(P("from.md"), P("to.md"), overwrite: false));
        f.Move(P("from.md"), P("to.md"), overwrite: true);
        Assert.False(f.Exists(P("from.md")));
        Assert.Equal("new", f.ReadAllText(P("to.md")));
    }

    [Fact] public void A_folder_moves_whole_with_what_is_in_it_and_never_onto_one_there()
    {
        var f = Make();
        f.WriteAllText(P("old/a.md"), "a");
        f.WriteAllText(P("old/sub/b.md"), "b");
        f.WriteAllText(P("taken/x.md"), "x");
        Assert.ThrowsAny<IOException>(() => f.MoveFolder(P("old"), P("taken")));
        f.MoveFolder(P("old"), P("new"));
        Assert.False(f.DirectoryExists(P("old")));
        Assert.Equal("a", f.ReadAllText(P("new/a.md")));
        Assert.Equal("b", f.ReadAllText(P("new/sub/b.md")));
        Assert.Equal("x", f.ReadAllText(P("taken/x.md")));
    }

    [Fact] public void Copy_keeps_the_source_and_refuses_an_existing_target()
    {
        var f = Make();
        f.WriteAllText(P("s.md"), "same");
        f.Copy(P("s.md"), P("t.md"));
        Assert.Equal("same", f.ReadAllText(P("t.md")));
        Assert.True(f.Exists(P("s.md")));
        Assert.ThrowsAny<IOException>(() => f.Copy(P("s.md"), P("t.md")));
    }

    [Fact] public void A_range_is_read_from_an_offset_and_stops_at_the_end_of_the_file()
    {
        var f = Make();
        f.WriteAllBytes(P("r.bin"), [1, 2, 3, 4, 5]);
        Assert.Equal([2, 3], f.ReadRange(P("r.bin"), 1, 2));
        Assert.Equal([4, 5], f.ReadRange(P("r.bin"), 3, 1000));
        Assert.Empty(f.ReadRange(P("r.bin"), 5, 10));
    }

    [Fact] public void Appended_bytes_go_on_the_end_of_the_file()
    {
        var f = Make();
        f.WriteAllBytes(P("a.bin"), [1, 2]);
        f.AppendBytes(P("a.bin"), [3, 4]);
        Assert.Equal([1, 2, 3, 4], f.ReadAllBytes(P("a.bin")));
    }
    [Fact] public void Delete_removes_the_file_and_ignores_a_missing_one()
    {
        var f = Make();
        f.WriteAllText(P("g.md"), "x");
        f.Delete(P("g.md"));
        f.Delete(P("g.md"));
        Assert.False(f.Exists(P("g.md")));
    }

    [Fact] public void An_empty_folder_is_deleted_and_one_with_a_file_is_not()
    {
        var f = Make();
        f.CreateDirectory(P("e"));
        Assert.True(f.IsEmpty(P("e")));
        f.WriteAllText(P("e", "a.md"), "x");
        Assert.False(f.IsEmpty(P("e")));
        Assert.ThrowsAny<IOException>(() => f.DeleteFolder(P("e")));
        f.Delete(P("e", "a.md"));
        f.DeleteFolder(P("e"));
        Assert.False(f.DirectoryExists(P("e")));
    }

    [Fact] public void A_folder_with_files_and_folders_in_it_is_deleted_whole()
    {
        var f = Make();
        f.WriteAllText(P("t", "a.md"), "x");
        f.WriteAllText(P("t", "sub", "b.md"), "y");
        f.DeleteTree(P("t"));
        Assert.False(f.DirectoryExists(P("t")));
        Assert.False(f.Exists(P("t", "sub", "b.md")));
        Assert.ThrowsAny<IOException>(() => f.DeleteTree(P("t")));
    }

    [Fact] public void A_new_file_is_created_once_and_never_over_another()
    {
        var f = Make();
        Assert.True(f.TryCreateNew(P("n", "lock.txt"), "one"));
        Assert.False(f.TryCreateNew(P("n", "lock.txt"), "two"));
        Assert.Equal("one", f.ReadAllTextShared(P("n", "lock.txt")));
    }

    [Fact] public void A_file_held_open_by_another_reader_can_still_be_read_shared()
    {
        var f = Make();
        f.WriteAllText(P("h.txt"), "text");
        Assert.Equal("text", f.ReadAllTextShared(P("h.txt")));
        Assert.ThrowsAny<IOException>(() => f.ReadAllTextShared(P("missing.txt")));
    }
    [Fact] public void A_stamp_changes_when_the_file_does()
    {
        var f = Make();
        f.WriteAllText(P("s.md"), "one");
        var before = f.Stamp(P("s.md"));
        f.WriteAllText(P("s.md"), "three");
        var after = f.Stamp(P("s.md"));
        Assert.Equal(3, before.Length);
        Assert.Equal(5, after.Length);
        Assert.NotEqual(before, after);
    }

    [Fact] public void Copy_overwrites_only_when_told_to()
    {
        var f = Make();
        f.WriteAllText(P("a.md"), "new");
        f.WriteAllText(P("b.md"), "old");
        Assert.ThrowsAny<IOException>(() => f.Copy(P("a.md"), P("b.md"), overwrite: false));
        f.Copy(P("a.md"), P("b.md"), overwrite: true);
        Assert.Equal("new", f.ReadAllText(P("b.md")));
        f.Copy(P("a.md"), P("deep", "c.md"), overwrite: true);
        Assert.Equal("new", f.ReadAllText(P("deep", "c.md")));
    }

    [Fact] public void A_lock_is_taken_once_held_while_open_and_gone_when_released()
    {
        var f = Make();
        var file = P("locks", "x.lock");
        Assert.False(f.IsHeld(file));
        using (var held = f.TryLock(file))
        {
            Assert.NotNull(held);
            Assert.Null(f.TryLock(file));
            Assert.True(f.IsHeld(file));
        }
        Assert.False(f.Exists(file));
        Assert.False(f.IsHeld(file));
        using var again = f.TryLock(file);
        Assert.NotNull(again);
    }

    [Fact] public void A_file_has_a_creation_time()
    {
        var f = Make();
        var before = DateTime.UtcNow.AddMinutes(-1);
        f.WriteAllText(P("c.md"), "x");
        Assert.True(f.CreatedUtc(P("c.md")) > before);
        Assert.True(f.CreatedUtc(Root) > before);
    }
}

public class DiskFileStoreContract : FileStoreContract
{
    protected override IFileStore Make() => DiskFileStore.Instance;
    public override void Dispose() { try { Directory.Delete(Root, true); } catch (DirectoryNotFoundException) { } }
}

public class MemoryFileStoreContract : FileStoreContract
{
    protected override IFileStore Make() => new MemoryFileStore();
}
