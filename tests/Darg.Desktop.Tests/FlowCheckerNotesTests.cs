using Avalonia.Headless.XUnit;
using Darg.Core;

namespace Darg.Desktop.Tests;

public class FlowCheckerNotesTests
{
    [AvaloniaFact]
    public async Task A_checker_stage_gets_the_weakening_findings_in_its_prompt_and_they_are_read_off_the_UI_thread()
    {
        using var app = DargApp.Make();
        await app.Start();
        var claude = new MemoryClaude(app);
        var uiThread = Environment.CurrentManagedThreadId;
        var readOn = -1;
        var flow = FlowStore.Parse(FlowStore.Starter)!;
        app.Agents.RunFlow(flow, "FAKE_VERDICT PASS a change", "notes", checkerNotes: () =>
        {
            readOn = Environment.CurrentManagedThreadId;
            return "WEAKENING-FINDING Tests removed (tests/FooTests.cs): 1 fewer test";
        });
        await app.Until(() => claude.Prompts().Any(p => p.Contains("You are the QA")), "the QA stage to start", 60);
        var qa = claude.Prompts().First(p => p.Contains("You are the QA"));
        Assert.Contains("WEAKENING-FINDING Tests removed (tests/FooTests.cs)", qa);
        Assert.DoesNotContain(claude.Prompts().Where(p => p.Contains("You are the Engineer") || p.Contains("You are the Designer")), p => p.Contains("WEAKENING-FINDING"));
        Assert.NotEqual(-1, readOn);
        Assert.NotEqual(uiThread, readOn);
        Assert.Equal("", app.Crashes());
    }
}
