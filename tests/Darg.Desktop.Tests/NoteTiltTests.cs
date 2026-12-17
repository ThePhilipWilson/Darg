using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class NoteTiltTests
{
    [Theory]
    [InlineData("WOR-0515", -1.65)]
    [InlineData("NOTE-1", -1.1)]
    [InlineData("abc", 1.1)]
    public void A_note_tilts_by_a_fixed_amount_that_no_process_seed_changes(string id, double angle)
    {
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
