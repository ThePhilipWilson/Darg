using Darg.Core;
using Xunit;

namespace Darg.Core.Tests;

public class PlanListKeptTests
{
    readonly MemoryFileStore _files = new();
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-mem-plankept", "design");
    string Write(string name, string body)
    {
        var f = Path.Combine(_dir, name);
        _files.WriteAllText(f, "---\nkind: feature\nstatus: draft\n---\n# " + name + "\n" + body);
        return f;
    }

    [Fact]
    public void The_same_list_comes_back_until_a_plan_file_changes()
    {
        Write("a.md", "one");
        var first = PlanStore.ListKept(_dir, _files);
        Assert.Same(first, PlanStore.ListKept(_dir, _files));
        Assert.Single(first);
    }

    [Fact]
    public void An_edit_a_new_plan_and_a_delete_are_all_seen_at_once()
    {
        var a = Write("a.md", "one");
        var first = PlanStore.ListKept(_dir, _files);
        Write("a.md", "one, edited and longer");
        Assert.NotSame(first, PlanStore.ListKept(_dir, _files));
        var second = PlanStore.ListKept(_dir, _files);
        Write("b.md", "two");
        Assert.Equal(2, PlanStore.ListKept(_dir, _files).Count);
        _files.Delete(a);
        Assert.Single(PlanStore.ListKept(_dir, _files));
        Assert.NotSame(second, PlanStore.ListKept(_dir, _files));
    }
}
