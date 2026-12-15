using System.Diagnostics;

namespace Darg.Core.Tests;

/// <summary>
/// WOR-0488: the counted baseline covers every rule banned-api.survey.globalconfig names, not only RS0030. A rule gaining
/// a hit in a baselined or a new file fails tools/banned-baseline.ps1 -Check, and the build fails on a new violation of a
/// kept IDisposableAnalyzers rule in a file that has no baseline section.
/// </summary>
public class CountedBaselineTests
{
    static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    const string Baseline = """
        root = false

        [Darg.Core/Board.cs]
        # count RS0030: 2
        # count IDISP004: 1
        dotnet_diagnostic.IDISP004.severity = none
        dotnet_diagnostic.RS0030.severity = none

        [Darg.Core/Old.cs]
        # count: 3
        dotnet_diagnostic.RS0030.severity = none
        """;

    static string Line(string file, int n, string rule) => $@"{Path.Combine(Repo(), file)}({n},5): warning {rule}: something [x.csproj]";

    static (int Exit, string Output) Check(params string[] log)
    {
        var dir = Path.Combine(Path.GetTempPath(), "darg-baseline-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "baseline"), Baseline);
            File.WriteAllLines(Path.Combine(dir, "log"), log);
            var psi = new ProcessStartInfo("pwsh") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-NoProfile", "-File", Path.Combine(Repo(), "tools", "banned-baseline.ps1"), "-Check",
                "-Log", Path.Combine(dir, "log"), "-Config", Path.Combine(dir, "baseline") }) psi.ArgumentList.Add(a);
            var (o, e, code) = BoundedGit.Run(psi, "banned-baseline.ps1 -Check", TimeSpan.FromMinutes(2));
            return (code, o + e);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static string[] Same() => new[]
    {
        Line("src/Darg.Core/Board.cs", 10, "RS0030"), Line("src/Darg.Core/Board.cs", 20, "RS0030"),
        Line("src/Darg.Core/Board.cs", 30, "IDISP004"),
        Line("src/Darg.Core/Old.cs", 1, "RS0030"), Line("src/Darg.Core/Old.cs", 2, "RS0030"), Line("src/Darg.Core/Old.cs", 3, "RS0030"),
    };

    [Fact]
    public void The_check_passes_when_every_rule_matches_its_count_and_counts_the_old_format_as_RS0030()
    {
        var (exit, o) = Check(Same());
        Assert.True(exit == 0, o);
    }

    [Fact]
    public void A_build_prints_each_hit_twice_and_it_counts_once()
    {
        var (exit, o) = Check(Same().Concat(Same()).ToArray());
        Assert.True(exit == 0, o);
    }

    [Fact]
    public void A_kept_rule_gaining_a_hit_in_a_baselined_file_fails()
    {
        var (exit, o) = Check(Same().Append(Line("src/Darg.Core/Board.cs", 40, "IDISP004")).ToArray());
        Assert.Equal(1, exit);
        Assert.Matches(@"UP\s+src/Darg\.Core/Board\.cs has 2 IDISP004 hits, the baseline allows 1", o);
    }

    [Fact]
    public void A_kept_rule_with_a_hit_in_a_file_the_baseline_does_not_list_fails()
    {
        var (exit, o) = Check(Same().Append(Line("src/Darg.Core/Fresh.cs", 4, "IDISP003")).ToArray());
        Assert.Equal(1, exit);
        Assert.Matches(@"NEW\s+src/Darg\.Core/Fresh\.cs has 1 IDISP003 hit", o);
    }

    [Fact]
    public void A_second_rule_in_a_baselined_file_is_a_new_hit_of_that_rule()
    {
        var (exit, o) = Check(Same().Append(Line("src/Darg.Core/Old.cs", 9, "IDISP006")).ToArray());
        Assert.Equal(1, exit);
        Assert.Matches(@"NEW\s+src/Darg\.Core/Old\.cs has 1 IDISP006 hit", o);
    }

    [Fact]
    public void A_banned_call_gaining_a_hit_still_fails_and_a_count_going_down_has_to_be_lowered()
    {
        var (up, upOut) = Check(Same().Append(Line("src/Darg.Core/Board.cs", 50, "RS0030")).ToArray());
        Assert.Equal(1, up);
        Assert.Contains("UP    src/Darg.Core/Board.cs has 3 RS0030 hits", upOut);

        var (down, downOut) = Check(Same().Where(l => !l.Contains("IDISP004")).ToArray());
        Assert.Equal(1, down);
        Assert.Contains("GONE  src/Darg.Core/Board.cs has no IDISP004 hits left", downOut);
    }

    [Fact]
    public void A_banned_call_in_an_adapter_is_no_hit_and_an_unlisted_rule_is_not_counted()
    {
        var (exit, o) = Check(Same().Concat(new[]
        {
            Line("src/Darg.Core/Notes/Adapters/RealFiles.cs", 3, "RS0030"),
            Line("src/Darg.Core/Board.cs", 60, "CS8602"),
            Line("src/Darg.Core/Board.cs", 61, "IDISP012"), // an IDisposableAnalyzers rule nobody counts
        }).ToArray());
        Assert.True(exit == 0, o);
    }

    [Fact]
    public void Every_counted_rule_is_an_error_in_the_root_editorconfig_and_the_pack_is_referenced()
    {
        var repo = Repo();
        var rules = File.ReadAllLines(Path.Combine(repo, "banned-api.survey.globalconfig"))
            .Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^dotnet_diagnostic\.([A-Za-z]+\d+)\.severity = warning$"))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("RS0030", rules);
        Assert.Contains("IDISP004", rules);
        var root = File.ReadAllLines(Path.Combine(repo, ".editorconfig"));
        Assert.All(rules, r => Assert.Contains(root, l => l.Trim() == $"dotnet_diagnostic.{r}.severity = error"));
        Assert.Contains("IDisposableAnalyzers", File.ReadAllText(Path.Combine(repo, "banned-api.props")));
    }

    [Fact]
    public void A_new_undisposed_disposable_fails_the_build_unless_its_file_is_in_the_baseline()
    {
        var repo = Repo();
        var dir = Path.Combine(Path.GetTempPath(), "darg-idisp-rule-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.Copy(Path.Combine(repo, "NuGet.config"), Path.Combine(dir, "NuGet.config"));
            File.Copy(Path.Combine(repo, ".editorconfig"), Path.Combine(dir, ".editorconfig"));
            File.WriteAllText(Path.Combine(dir, "Probe.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <Import Project="{{Path.Combine(repo, "banned-api.props")}}" />
                </Project>
                """);
            var feature = Path.Combine(dir, "Report.cs");
            File.WriteAllText(feature, "namespace Feature; public class Report { public int Size() { using var s = new MemoryStream(); return (int)s.Length; } }\n");
            var (okExit, okOut) = Build(dir);
            Assert.True(okExit == 0, "a disposable that is disposed builds:\n" + okOut);

            File.WriteAllText(feature, "namespace Feature; public class Report { public void Run() { new MemoryStream(); } }\n");
            var (badExit, badOut) = Build(dir);
            Assert.NotEqual(0, badExit);
            Assert.Matches(@"Report\.cs\(\d+,\d+\): error IDISP004", badOut);

            // the same file with a baseline section is let through, as src/.editorconfig does for an existing one
            File.AppendAllText(Path.Combine(dir, ".editorconfig"), "\n[Report.cs]\ndotnet_diagnostic.IDISP004.severity = none\n");
            var (inExit, inOut) = Build(dir);
            Assert.True(inExit == 0, "a baselined file builds:\n" + inOut);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static (int Exit, string Output) Build(string folder)
    {
        var psi = new ProcessStartInfo("dotnet", "build -v q -nologo -nodeReuse:false")
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var k in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(k => k.StartsWith("DARG_")).ToList())
            psi.Environment.Remove(k);
        var (o, e, code) = BoundedGit.Run(psi, "dotnet build (a probe project)", TimeSpan.FromMinutes(4));
        return (code, o + e);
    }
}