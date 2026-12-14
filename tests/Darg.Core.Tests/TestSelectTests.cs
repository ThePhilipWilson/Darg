using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Darg.Core.Tests;

/// <summary>tools/test-select.ps1 (WOR-0505): which tests a change needs. A change in one area runs that area's tests, a
/// change to shared code, a project file or tooling runs everything, a docs-only change runs nothing, and every test class
/// is in some area (a class in none would run only in the full suite, which is how it would quietly go unrun).</summary>
public sealed class TestSelectTests
{
    static JsonElement Select(params string[] files)
    {
        var (code, output) = Pwsh($"& '{Script()}' -Quiet -Files {string.Join(",", files.Select(f => $"'{f}'"))} | ConvertTo-Json -Compress");
        Assert.True(code == 0, output);
        return JsonDocument.Parse(output).RootElement;
    }

    static string Mode(JsonElement r) => r.GetProperty("Mode").GetString()!;

    [Fact]
    public void A_change_in_one_area_picks_that_areas_tests_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = Select("src/Darg.Core/LeavingCheck.cs", "tests/Darg.Core.Tests/LeavingWaitTests.cs");
        Assert.Equal("Areas", Mode(r));
        Assert.Equal(["leaving"], r.GetProperty("Areas").EnumerateArray().Select(a => a.GetString()).ToArray());
        var filter = r.GetProperty("Filter").GetString()!;
        Assert.Contains("FullyQualifiedName~.Leaving", filter);
        Assert.DoesNotContain("Sync", filter);
    }

    [Theory]
    [InlineData("src/Darg.Core/Board.cs")]                      // code many areas use
    [InlineData("src/Darg.Core/Darg.Core.csproj")]              // a project file
    [InlineData("tools/test.ps1")]                              // the runner
    [InlineData("tests/Darg.Desktop.Tests/DargApp.cs")]         // a shared test helper
    [InlineData("src/Darg.Core/SomethingNoAreaNamesAtAll.cs")]  // unknown source: the safe answer is everything
    public void Shared_code_unknown_code_and_tooling_pick_the_whole_suite(string file)
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = Select(file);
        Assert.Equal("Full", Mode(r));
        Assert.Contains(file, r.GetProperty("Reasons")[0].GetString());
    }

    [Fact]
    public void A_docs_only_change_picks_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("None", Mode(Select("docs/PLAN.md", ".darg/tasks/Main/items/X.md")));
    }

    [Fact]
    public void One_shared_file_among_area_files_makes_it_the_whole_suite()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("Full", Mode(Select("src/Darg.Core/LeavingCheck.cs", "src/Darg.Core/Board.cs")));
    }

    [Fact]
    public void Every_test_class_is_in_an_area()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (code, output) = Pwsh($"& '{Script()}' -Audit");
        Assert.True(code == 0, output);
        Assert.StartsWith("0 test files in no area", output.Trim());
    }

    static string Script() => Path.Combine(RepoRoot(), "tools", "test-select.ps1");

    static (int Code, string Output) Pwsh(string command)
    {
        var psi = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = RepoRoot() };
        foreach (var a in new[] { "-NoProfile", "-Command", command }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output + err.Result);
    }

    static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Darg.sln"))) return d.FullName;
        throw new InvalidOperationException("Couldn't find Darg.sln above " + AppContext.BaseDirectory);
    }
}
