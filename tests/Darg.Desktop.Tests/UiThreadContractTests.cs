using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Darg.Desktop;
using Darg.Desktop.Adapters;

namespace Darg.Desktop.Tests;

/// <summary>What every <see cref="IUiThread"/> does, run against the real adapter and the fake (WOR-0493), so the fake
/// cannot drift from Avalonia's dispatcher. <see cref="Pump"/> runs what the implementation has queued.</summary>
public abstract class UiThreadContract
{
    protected abstract IUiThread Make();
    protected abstract void Pump(IUiThread ui);

    [AvaloniaFact]
    public void Post_never_runs_the_work_inline()
    {
        var ui = Make();
        var ran = false;
        ui.Post(() => ran = true);
        Assert.False(ran);
        Pump(ui);
        Assert.True(ran);
    }

    [AvaloniaFact]
    public void Posts_run_in_the_order_they_were_made()
    {
        var ui = Make();
        var order = new List<int>();
        for (var i = 0; i < 5; i++) { var n = i; ui.Post(() => order.Add(n)); }
        Pump(ui);
        Assert.Equal([0, 1, 2, 3, 4], order);
    }

    [AvaloniaFact]
    public void Background_work_waits_for_normal_work_posted_after_it()
    {
        var ui = Make();
        var order = new List<string>();
        ui.Post(() => order.Add("background"), UiPriority.Background);
        ui.Post(() => order.Add("normal"));
        Pump(ui);
        Assert.Equal(["normal", "background"], order);
    }

    [AvaloniaFact]
    public async Task InvokeAsync_gives_back_what_the_work_returned()
    {
        var ui = Make();
        var result = ui.InvokeAsync(() => 42);
        var sync = ui.InvokeAsync(() => Task.FromResult("done"));
        Pump(ui);
        Assert.Equal(42, await result);
        Assert.Equal("done", await sync);
    }

    [AvaloniaFact]
    public async Task InvokeAsync_of_an_action_and_of_a_task_run_the_work()
    {
        var ui = Make();
        var ran = new List<string>();
        var a = ui.InvokeAsync(() => ran.Add("action"));
        var b = ui.InvokeAsync(() => { ran.Add("task"); return Task.CompletedTask; });
        Pump(ui);
        await a;
        await b;
        Assert.Equal(["action", "task"], ran);
    }

    [AvaloniaFact]
    public async Task InvokeAsync_hands_an_exception_to_the_caller()
    {
        var ui = Make();
        var t = ui.InvokeAsync((Func<int>)(() => throw new InvalidOperationException("boom")));
        Pump(ui);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => t);
        Assert.Equal("boom", e.Message);
    }

    [AvaloniaFact]
    public void Priorities_run_loaded_then_normal_then_input_then_background()
    {
        var ui = Make();
        var order = new List<string>();
        ui.Post(() => order.Add("background"), UiPriority.Background);
        ui.Post(() => order.Add("input"), UiPriority.Input);
        ui.Post(() => order.Add("loaded"), UiPriority.Loaded);
        ui.Post(() => order.Add("normal"));
        Pump(ui);
        Assert.Equal(["loaded", "normal", "input", "background"], order);
    }

    [AvaloniaFact]
    public void Invoke_on_the_ui_thread_runs_inline_and_gives_back_the_result()
    {
        var ui = Make();
        Assert.Equal(7, ui.Invoke(() => 7));
    }

    [AvaloniaFact]
    public async Task Invoke_from_another_thread_waits_for_the_ui_thread()
    {
        var ui = Make();
        var ran = Task.Run(() => ui.Invoke(() => Environment.CurrentManagedThreadId));
        for (var i = 0; i < 400 && !ran.IsCompleted; i++) { Pump(ui); await Task.Delay(5); }
        Assert.Equal(Environment.CurrentManagedThreadId, await ran);
    }

    [AvaloniaFact]
    public void CheckAccess_is_true_here_and_false_on_another_thread()
    {
        var ui = Make();
        Assert.True(ui.CheckAccess());
        Assert.False(Task.Factory.StartNew(() => ui.CheckAccess(), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Result);
    }
}

public class AvaloniaUiThreadContractTests : UiThreadContract
{
    protected override IUiThread Make() => new AvaloniaUiThread();
    protected override void Pump(IUiThread ui) => Dispatcher.UIThread.RunJobs();
}

public class FakeUiThreadContractTests : UiThreadContract
{
    protected override IUiThread Make() => new FakeUiThread();
    protected override void Pump(IUiThread ui) => ((FakeUiThread)ui).RunPending();
}
