using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class MistakeGateViewTests
{
    static string Entry(int n) => $"### 2026-12-{n:00}: Mistake number {n}\n\n- **Caught by:** user\n- **Category:** `default-trust`\n\n";

    [AvaloniaFact]
    public async Task The_Mistakes_section_makes_one_card_when_a_class_reaches_three_and_none_for_a_fourth()
    {
        var files = new MemoryFileStore();
        var root = Path.Combine(Path.GetTempPath(), "darg-mem-gate-view");
        var boards = Path.Combine(root, "boards");
        var board = BoardStore.CreateBoard(files, boards, "Main", ["To Do", "In Progress", "Done"], "MAI");
        var file = Path.Combine(root, "mistakes", MistakeLog.FileName);
        files.WriteAllText(file, "## Entries\n\n" + Entry(1) + Entry(2));
        var made = new List<GateCard>();
        var vm = new MistakesViewModel(file, "Proj", new NoShellOpen(), files, new FakeFileWatch())
        {
            CardsNow = () => CardIndex.Read(files, boards),
            MakeGateCard = g => { made.Add(g); BoardStore.Create(files, board, g.Title, g.Description, g.Labels); return Task.CompletedTask; },
        };
        try
        {
            await vm.CheckGate();
            Assert.Empty(made);

            files.WriteAllText(file, "## Entries\n\n" + Entry(1) + Entry(2) + Entry(3));
            vm.Reload();
            await vm.CheckGate();
            var gate = Assert.Single(made);
            Assert.Equal("default-trust", gate.Category);
            Assert.All(new[] { 1, 2, 3 }, n => Assert.Contains($"Mistake number {n}", gate.Description));

            files.WriteAllText(file, "## Entries\n\n" + Entry(1) + Entry(2) + Entry(3) + Entry(4));
            vm.Reload();
            await vm.CheckGate();
            Assert.Single(made);
        }
        finally { vm.Dispose(); }
    }
}
