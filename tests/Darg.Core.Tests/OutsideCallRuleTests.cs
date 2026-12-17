using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

/// <summary>
/// WOR-0479, docs/csharp-standards.md: nothing a feature calls outside its own scope is reached directly. The build
/// refuses a banned API outside an adapter (BannedSymbols.txt, the Microsoft.CodeAnalysis.BannedApiAnalyzers package),
/// and what was already there is in src/.editorconfig, per file with a count that may only go down.
/// </summary>
public class OutsideCallRuleTests
{
    internal static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    // A project the size of a feature: the repo's own props and symbol list, a feature class and an adapter.
    internal static (int Exit, string Output) Build(string folder)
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

    const string Clean = "namespace Feature; public class Report { public string Title(TimeProvider clock) => clock.GetUtcNow().ToString(\"d\", System.Globalization.CultureInfo.InvariantCulture); }\n";
    const string Dirty = "namespace Feature; public class Report { public string Title() => File.ReadAllText(\"x\") + DateTime.UtcNow; }\n";

    [Fact]
    public void A_banned_call_in_a_feature_class_fails_the_build_and_the_same_call_in_an_adapter_does_not()
    {
        var repo = Repo();
        var dir = Path.Combine(Path.GetTempPath(), "darg-outside-rule-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "Notes", "Adapters"));
        try
        {
            File.Copy(Path.Combine(repo, "NuGet.config"), Path.Combine(dir, "NuGet.config"));
            File.Copy(Path.Combine(repo, ".editorconfig"), Path.Combine(dir, ".editorconfig"));   // RS0030 is an error here, and Adapters/ is exempt
            File.WriteAllText(Path.Combine(dir, "Probe.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup><AdditionalFiles Include="{{Path.Combine(repo, "src", "Darg.Core", "BannedSymbols.txt")}}" /></ItemGroup>
                  <Import Project="{{Path.Combine(repo, "banned-api.props")}}" />
                </Project>
                """);
            // the one place the outside is touched
            File.WriteAllText(Path.Combine(dir, "Notes", "Adapters", "RealFiles.cs"),
                "namespace Feature; public class RealFiles { public string Read(string p) => File.ReadAllText(p); }\n");
            var feature = Path.Combine(dir, "Report.cs");

            File.WriteAllText(feature, Clean);
            var (okExit, okOut) = Build(dir);
            Assert.True(okExit == 0, "a feature that takes a TimeProvider, with the call in its adapter, builds:\n" + okOut);

            File.WriteAllText(feature, Dirty);
            var (badExit, badOut) = Build(dir);
            Assert.NotEqual(0, badExit);
            Assert.Matches(@"Report\.cs\(\d+,\d+\): error RS0030: The symbol 'File'", badOut);
            Assert.Matches(@"Report\.cs\(\d+,\d+\): error RS0030: The symbol 'DateTime\.UtcNow'", badOut);
            Assert.DoesNotContain("RealFiles.cs", badOut);   // the adapter is exempt

            File.WriteAllText(feature, Clean);
            var (backExit, backOut) = Build(dir);
            Assert.True(backExit == 0, "with the banned call removed it builds again:\n" + backOut);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_baseline_is_one_file_with_a_count_that_adds_up_and_names_no_adapter()
    {
        var repo = Repo();
        var lines = File.ReadAllLines(Path.Combine(repo, "src", ".editorconfig"));
        var total = int.Parse(lines.Select(l => Regex.Match(l, @"^# total: (\d+)$")).First(m => m.Success).Groups[1].Value);
        var files = int.Parse(lines.Select(l => Regex.Match(l, @"^# files: (\d+)$")).First(m => m.Success).Groups[1].Value);

        string? cur = null;
        var counts = new Dictionary<string, int>();   // "<file>|<rule>"
        foreach (var l in lines)
        {
            var s = Regex.Match(l, @"^\[(Darg\..+)\]$");
            if (s.Success) { cur = s.Groups[1].Value; continue; }
            var c = Regex.Match(l, @"^# count ([A-Z]+\d+): (\d+)$");
            if (c.Success && cur is not null) counts[cur + "|" + c.Groups[1].Value] = int.Parse(c.Groups[2].Value);
        }

        Assert.Equal(files, counts.Keys.Select(k => k.Split('|')[0]).Distinct().Count());
        Assert.Equal(total, counts.Values.Sum());
        Assert.All(counts, kv =>
        {
            var file = kv.Key.Split('|')[0];
            Assert.True(File.Exists(Path.Combine(repo, "src", file)), $"{file} is in the baseline but is not a file: take it out");
            if (!kv.Key.EndsWith("|CMT001", StringComparison.Ordinal)) Assert.DoesNotContain("/Adapters/", file);   // an adapter needs no entry for an outside call; a comment is counted there too
            Assert.True(kv.Value > 0, kv.Key);
            Assert.Contains(lines, l => l == $"dotnet_diagnostic.{kv.Key.Split('|')[1]}.severity = none");
        });
    }
    [Fact]
    public void Both_projects_carry_the_rule()
    {
        var repo = Repo();
        foreach (var p in new[] { "src/Darg.Core/Darg.Core.csproj", "src/Darg.Desktop/Darg.Desktop.csproj" })
        {
            var text = File.ReadAllText(Path.Combine(repo, p));
            Assert.Contains("banned-api.props", text);
            Assert.Contains("BannedSymbols.txt", text);
        }
        Assert.Contains("BannedApiAnalyzers", File.ReadAllText(Path.Combine(repo, "banned-api.props")));
        Assert.Contains("Dispatcher.UIThread", File.ReadAllText(Path.Combine(repo, "src/Darg.Desktop/BannedSymbols.txt")));
    }
}



