using Darg.Core;
using Darg.Core.Boards;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class ReportStoreBugCardPromptTests
{
    static Card Make(string kind) => new("RIG-9", "t", "Backlog", "", kind, [], "x.md", "");

    [Fact]
    public void Bug_prompt_carries_the_reproduce_first_steps()
    {
        var p = AgentsViewModel.CardPrompt("Darg", Make("Bug"), "C:/x.md");
        Assert.Contains("broken end state and the correct one", p);
        Assert.Contains("commit that failing test before the fix and quote it failing", p);
        Assert.Contains("undo anything you changed for a guess", p);
    }

    [Fact]
    public void Task_prompt_has_none_of_them()
    {
        var p = AgentsViewModel.CardPrompt("Darg", Make("Task"), "C:/x.md");
        Assert.DoesNotContain("Bug steps", p);
        Assert.DoesNotContain("failing test before the fix", p);
    }

    [Fact]
    public void Bug_QA_report_and_QA_run_ask_for_failing_then_passing_output_and_a_task_doesnt()
    {
        var bug = Make("Bug"); var task = Make("Task");
        Assert.Contains("failing without the fix and passing with it", ReportStore.Rules("r", bug, "QA", "a1"));
        Assert.DoesNotContain("failing without the fix", ReportStore.Rules("r", task, "QA", "a1"));
        Assert.Contains("run that test before the fix and after", ReportStore.QaRunPrompt("Darg", bug, "x.md", "Done"));
        Assert.DoesNotContain("run that test before the fix", ReportStore.QaRunPrompt("Darg", task, "x.md", "Done"));
    }
}
