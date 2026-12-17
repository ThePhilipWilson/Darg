using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Extensions;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using NetArch = NetArchTest.Rules.Types;

namespace SeamTrial;

public class ArchTests
{
    static readonly Lazy<ArchUnitNET.Domain.Architecture> Arch = new(() => new ArchLoader()
        .LoadAssemblies(typeof(Darg.Core.Boards.BoardStore).Assembly, typeof(Darg.Desktop.App).Assembly).Build());

    [Fact]
    public void NetArchTest_core_does_not_depend_on_desktop()
    {
        var r = NetArch.InAssembly(typeof(Darg.Core.Boards.BoardStore).Assembly).ShouldNot().HaveDependencyOn("Darg.Desktop").GetResult();
        Assert.True(r.IsSuccessful, "violations: " + string.Join(", ", r.FailingTypeNames ?? []));
    }

    [Fact]
    public void NetArchTest_how_many_core_types_depend_on_System_IO_File()
    {
        var r = NetArch.InAssembly(typeof(Darg.Core.Boards.BoardStore).Assembly).That().DoNotHaveName("Pipes").ShouldNot().HaveDependencyOn("System.IO.File").GetResult();
        Console.WriteLine($"NetArchTest: {r.FailingTypeNames?.Count ?? 0} Core types depend on System.IO.File outside Pipes");
    }

    [Fact]
    public void ArchUnitNET_core_does_not_depend_on_desktop()
    {
        var core = Types().That().ResideInAssembly(typeof(Darg.Core.Boards.BoardStore).Assembly);
        var rule = core.Should().NotDependOnAny(Types().That().ResideInAssembly(typeof(Darg.Desktop.App).Assembly));
        rule.Check(Arch.Value);
    }

    [Fact]
    public void ArchUnitNET_how_many_types_call_File_methods()
    {
        var calls = Arch.Value.Types.Count(t => t.Dependencies.Any(d => d.Target.FullName == "System.IO.File"));
        Console.WriteLine($"ArchUnitNET: {calls} types depend on System.IO.File");
        Assert.True(calls >= 0);
    }
}



