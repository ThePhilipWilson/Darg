using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Darg.Desktop.Tests.TestApp))]
// One app, one DARG_HOME at a time: tests run one after another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
// One Application and one UI dispatcher for the whole run, as the real app has for its life. The default (PerTest)
// rebuilds both before every test, and work a test left running (an agent's output, a timer, a file watcher)
// that posts to Dispatcher.UIThread from another thread can land mid-rebuild: about one run in six failed in
// HeadlessUnitTestSession.EnsureIsolatedApplication with "a different thread owns it" (WOR-0127). Darg's own
// statics (the artifact server, the usage meter) outlived each test anyway; every test makes its own instance.
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]
// Fake claude's turn length and hold put back after every test, finally blocks and all (WOR-0396).
[assembly: Darg.Desktop.Tests.ResetFakeTurns]

namespace Darg.Desktop.Tests;

/// <summary>After each test, once its method has returned (its <c>finally</c> included, which a disposing app runs too
/// early for), FAKE_SECONDS and FAKE_HOLD go back to what <see cref="Sandbox"/> set. The variables are the process's and
/// tests run one after another in it, so one test's long turns reached every later test in its shard: CardsOffUiTests'
/// finally unset FAKE_SECONDS (fake claude's default is 60 s), and the tests after it timed out waiting 30 s for a turn.</summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ResetFakeTurnsAttribute : Xunit.v3.BeforeAfterTestAttribute
{
    public override void After(System.Reflection.MethodInfo methodUnderTest, Xunit.v3.IXunitTest test) => Sandbox.ResetFakeTurns();
}

/// <summary>The real App (App.axaml, themes, templates) on Avalonia's headless platform, drawn with Skia so
/// a test can save what the window shows. Set up before the app reads anything from its instance folder.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp()
    {
        Sandbox.Init();
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
    }
}
