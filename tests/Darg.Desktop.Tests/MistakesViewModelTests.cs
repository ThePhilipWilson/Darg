using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class MistakesViewModelTests
{
    const string Log = """
        ## Entries

        ### 2026-12-01: A

        - **Category:** `convention-miss`
        - **Class:** `attribution-footer`

        ### 2026-12-02: B

        - **Category:** `convention-miss`
        - **Class:** `attribution-footer`

        ### 2026-12-03: C

        - **Category:** `convention-miss`
        - **Class:** `attribution-footer`

        ### 2026-12-04: D

        - **Category:** `made-up-kind`
        - **Class:** `other-thing`
        """;

    static MistakesViewModel Open(out MemoryFileStore files)
    {
        files = new MemoryFileStore();
        var file = Path.Combine(Path.GetTempPath(), "darg-mem-mistakes-vm", MistakeLog.FileName);
        files.WriteAllText(file, Log);
        return new MistakesViewModel(file, "Proj", new NoShellOpen(), files, new FakeFileWatch());
    }

    [AvaloniaFact]
    public void An_unknown_category_is_shown_as_unknown_and_never_gated()
    {
        var vm = Open(out _);
        var unknown = Assert.Single(vm.Tally, t => t.Name == "made-up-kind");
        Assert.True(unknown.Unknown);
        Assert.Equal("made-up-kind (unknown)", unknown.Label);
        Assert.False(unknown.Due);
        Assert.False(vm.Tally.Single(t => t.Name == "convention-miss").Unknown);
        Assert.Contains("not in the category list: made-up-kind", vm.Status);
        Assert.Contains("made-up-kind (unknown)", vm.Entries.Single(e => e.Title == "D").Meta);
        vm.Dispose();
    }

    [AvaloniaFact]
    public void The_section_counts_by_class_and_filters_by_it()
    {
        var vm = Open(out _);
        Assert.Equal([("All", 4), ("attribution-footer", 3), ("other-thing", 1)], vm.ClassTally.Select(t => (t.Label, t.Count)));
        Assert.True(vm.ClassTally.Single(t => t.Name == "attribution-footer").Due);
        Assert.Contains("convention-miss, attribution-footer have come up 3+ times", vm.Status);
        vm.SelectedClass = vm.ClassTally.Single(t => t.Name == "attribution-footer");
        Assert.Equal(["C", "B", "A"], vm.Entries.Select(e => e.Title));
        vm.Dispose();
    }
}
