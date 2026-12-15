using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0515 (MA0021): a note's tilt came from string.GetHashCode, seeded per process, so it changed at every start.</summary>
public class NoteTiltTests
{
    [Theory]
    [InlineData("WOR-0515", -1.65)]
    [InlineData("NOTE-1", -1.1)]
    [InlineData("abc", 1.1)]
    public void A_note_tilts_by_a_fixed_amount_that_no_process_seed_changes(string id, double angle)
    {
        // the pinned numbers are what FNV-1a gives, worked out apart from the code; a seeded hash would give another one each run
        Assert.Equal(angle, NoteViewModel.TiltFor(id), 6);
        Assert.Equal(NoteViewModel.TiltFor(id), NoteViewModel.TiltFor(new string(id.ToCharArray())));
    }

    [Fact]
    public void The_tilt_stays_within_three_steps_either_way()
    {
        foreach (var id in Enumerable.Range(0, 200).Select(i => $"N-{i:0000}"))
            Assert.InRange(NoteViewModel.TiltFor(id), -3 * 0.55 - 1e-9, 3 * 0.55 + 1e-9);
    }
}
