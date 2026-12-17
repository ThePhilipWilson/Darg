using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Darg.Desktop.Tests.TestApp))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]
[assembly: Darg.Desktop.Tests.ResetFakeTurns]

namespace Darg.Desktop.Tests;

[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ResetFakeTurnsAttribute : Xunit.v3.BeforeAfterTestAttribute
{
    public override void After(System.Reflection.MethodInfo methodUnderTest, Xunit.v3.IXunitTest test) => Sandbox.ResetFakeTurns();
}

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
