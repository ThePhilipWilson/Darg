using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0504: a long agent name or state line ran on under the neighbouring controls (the header's pickers and Stop / Close
/// buttons, the list row's ×) and a name with line breaks piled its lines onto the rows below. Each is one trimmed line now.</summary>
public class AgentsChromeOverlapTests
{
    static double Left(Visual v, Visual top) => v.TranslatePoint(new Point(0, 0), top)!.Value.X;
    static double Right(Visual v, Visual top) => Left(v, top) + v.Bounds.Width;

    [AvaloniaFact]
    public async Task A_long_agent_name_trims_before_the_header_pickers_and_the_list_rows_x()
    {
        using var app = DargApp.Make();
        await app.Start();
        var name = "WOR-0474 Let the test suite run at least twelve instances at once and keep going until every one of them finishes cleanly · Engineer";
        var a = app.Agents.Start("hello", app.Repo, name: name);
        var b = app.Agents.Start("hello", app.Repo, name: "first line\nsecond line\nthird line of a prompt pasted in");
        await app.Api("show", new { project = "proj", section = "Agents" });
        app.Agents.Selected = a;
        await DargApp.Settle(300);
        app.Shot("agents-chrome");

        var top = (Visual)app.Window;
        var all = app.Window.GetVisualDescendants().ToList();
        var model = all.OfType<ComboBox>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == "Model");
        var title = all.OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Name == "HeaderName");
        Assert.True(Right(title, top) <= Left(model, top) + 0.5, $"the header's name ends at {Right(title, top)}, past the Model picker at {Left(model, top)}");
        Assert.True(title.Bounds.Height < 30, "the header's name is one line");

        var forgets = all.OfType<Button>().Where(x => x.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(x) == "Forget agent").ToList();
        Assert.True(forgets.Count >= 2);
        foreach (var x in forgets)
        {
            var row = x.FindAncestorOfType<DockPanel>()!;
            foreach (var t in row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text) && t.FindAncestorOfType<Button>() is null))
            {
                Assert.True(Right(t, top) <= Left(x, top) + 0.5, $"'{t.Text}' ends at {Right(t, top)}, past its row's × at {Left(x, top)}");
                Assert.True(t.Bounds.Height < 30, $"'{t.Text}' is one line");
            }
        }
        Assert.Equal("", app.Crashes());
    }
}
