#pragma warning disable RS0030, SEAM001 // contract test of the seam analyzers, which a real dotnet build of a probe project runs
using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

public class SeamRuleTests
{
    const string Markers = "namespace Probe; public sealed class AdapterAttribute : System.Attribute { } public sealed class CompositionRootAttribute : System.Attribute { }\n";

    static string Probe(string name, params (string File, string Text)[] files)
    {
        var repo = OutsideCallRuleTests.Repo();
        var dir = Path.Combine(Path.GetTempPath(), "darg-seam-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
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
        File.WriteAllText(Path.Combine(dir, "Markers.cs"), Markers);
        foreach (var (f, t) in files) File.WriteAllText(Path.Combine(dir, f), t);
        return dir;
    }

    static void Gone(string dir) { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact]
    public void A_new_static_hook_a_test_can_swap_fails_the_build_in_each_shape_and_a_readonly_one_does_not()
    {
        var dir = Probe("hook", ("Feature.cs", "namespace Probe; public interface IClock { DateTime Now(); } public class Feature { public static readonly Func<string> Fixed = () => \"x\"; public Func<string>? Own; public static int Count; }\n"));
        try
        {
            var (okExit, okOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(okExit == 0, "a readonly static, an instance field and a static int are not hooks:\n" + okOut);

            foreach (var (shape, code) in new[]
            {
                ("a static delegate field", "public static Func<string>? Reader;"),
                ("a static interface field", "public static IClock? Clock;"),
                ("a static property with a setter", "public static Action<string>? Capture { get; set; }"),
                ("a static AsyncLocal", "public static readonly AsyncLocal<string?> UseGit = new();"),
            })
            {
                File.WriteAllText(Path.Combine(dir, "Feature.cs"), $"namespace Probe; public interface IClock {{ DateTime Now(); }} public class Feature {{ {code} }}\n");
                var (exit, output) = OutsideCallRuleTests.Build(dir);
                Assert.True(exit != 0, shape + " must fail the build:\n" + output);
                Assert.Matches(@"Feature\.cs\(\d+,\d+\): error SEAM001: 'Feature\.\w+'", output);
            }

            File.WriteAllText(Path.Combine(dir, "Feature.cs"), "namespace Probe; public class Feature { }\n");
            var (backExit, backOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(backExit == 0, "with the hook removed it builds again:\n" + backOut);
        }
        finally { Gone(dir); }
    }

    [Fact]
    public void A_comment_of_any_kind_fails_the_build_naming_the_file_and_removing_it_builds_again()
    {
        var dir = Probe("comment", ("Feature.cs", "namespace Probe; public class Feature { string s = \"http://x // not a comment\";\n#if DEBUG\n#endif\n }\n"));
        File.AppendAllText(Path.Combine(dir, ".editorconfig"), "\n[*.cs]\ndotnet_diagnostic.CMT001.severity = error\n");
        try
        {
            var (okExit, okOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(okExit == 0, "a string holding // and a directive are no comment:\n" + okOut);

            foreach (var (kind, code) in new[]
            {
                ("a line comment", "// test\npublic class Feature { }"),
                ("a block comment", "/* test */ public class Feature { }"),
                ("a doc comment", "/// <summary>test</summary>\npublic class Feature { }"),
                ("a trailing comment", "public class Feature { int x; // test\n}"),
            })
            {
                File.WriteAllText(Path.Combine(dir, "Feature.cs"), "namespace Probe;\n" + code + "\n");
                var (exit, output) = OutsideCallRuleTests.Build(dir);
                Assert.True(exit != 0, kind + " must fail the build:\n" + output);
                Assert.Matches(@"Feature\.cs\(\d+,\d+\): error CMT001", output);
            }

            File.WriteAllText(Path.Combine(dir, "Feature.cs"), "namespace Probe; public class Feature { }\n");
            var (backExit, backOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(backExit == 0, "with the comment removed it builds again:\n" + backOut);
        }
        finally { Gone(dir); }
    }

    [Fact]
    public void The_phone_projects_take_the_comment_rule_from_comment_rule_props_and_a_comment_there_fails_the_build()
    {
        var repo = OutsideCallRuleTests.Repo();
        foreach (var name in new[] { "Darg.Mobile", "Darg.Android" })
            Assert.Contains("comment-rule.props", File.ReadAllText(Path.Combine(repo, "src", name, name + ".csproj")));

        var dir = Probe("phone", ("Feature.cs", "namespace Probe; public class Feature { }\n"));
        var proj = Path.Combine(dir, "Probe.csproj");
        File.WriteAllText(proj, File.ReadAllText(proj).Replace("banned-api.props", "comment-rule.props"));
        File.AppendAllText(Path.Combine(dir, ".editorconfig"), "\n[*.cs]\ndotnet_diagnostic.CMT001.severity = error\ndotnet_diagnostic.SEAM001.severity = none\ndotnet_diagnostic.SEAM002.severity = none\n");
        try
        {
            var (okExit, okOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(okExit == 0, okOut);

            File.WriteAllText(Path.Combine(dir, "Feature.cs"), "namespace Probe; public class Feature { }\n// test\n");
            var (exit, output) = OutsideCallRuleTests.Build(dir);
            Assert.NotEqual(0, exit);
            Assert.Matches(@"Feature\.cs\(\d+,\d+\): error CMT001", output);
        }
        finally { Gone(dir); }
    }

    [Fact]
    public void New_of_an_adapter_outside_the_composition_root_fails_the_build_and_inside_it_does_not()
    {
        var dir = Probe("adapter",
            ("Clock.cs", "namespace Probe; [Adapter] public class SystemClock { public DateTime Now() => DateTime.UtcNow; }\n"),
            ("Root.cs", "namespace Probe; [CompositionRoot] public class Root { public SystemClock Clock() => new SystemClock(); }\n"),
            ("Feature.cs", "namespace Probe; public class Feature { public Feature(SystemClock clock) { } }\n"));
        try
        {
            var (okExit, okOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(okExit == 0, "the root builds the adapter and the feature takes it:\n" + okOut);

            File.WriteAllText(Path.Combine(dir, "Feature.cs"), "namespace Probe; public class Feature { public Feature() { var c = new SystemClock(); } }\n");
            var (badExit, badOut) = OutsideCallRuleTests.Build(dir);
            Assert.NotEqual(0, badExit);
            Assert.Matches(@"Feature\.cs\(\d+,\d+\): error SEAM002: 'SystemClock'", badOut);
            Assert.DoesNotContain("Root.cs(", badOut);

            File.WriteAllText(Path.Combine(dir, "Feature.cs"), "namespace Probe; public class Feature { public Feature(SystemClock clock) { } }\n");
            var (backExit, backOut) = OutsideCallRuleTests.Build(dir);
            Assert.True(backExit == 0, "taking it in the constructor builds again:\n" + backOut);
        }
        finally { Gone(dir); }
    }

    [Fact]
    public void Both_projects_carry_the_seam_analyzer_and_the_markers_exist()
    {
        var repo = OutsideCallRuleTests.Repo();
        var props = File.ReadAllText(Path.Combine(repo, "banned-api.props"));
        Assert.Contains("tools/SeamAnalyzers/SeamAnalyzers.csproj", props);
        Assert.Contains("OutputItemType=\"Analyzer\"", props);
        foreach (var p in new[] { "src/Darg.Core/Darg.Core.csproj", "src/Darg.Desktop/Darg.Desktop.csproj" })
            Assert.Contains("banned-api.props", File.ReadAllText(Path.Combine(repo, p)));
        Assert.True(File.Exists(Path.Combine(repo, "tools", "SeamAnalyzers", "SeamAnalyzer.cs")));

        var editor = File.ReadAllText(Path.Combine(repo, ".editorconfig"));
        Assert.Contains("dotnet_diagnostic.SEAM001.severity = error", editor);
        Assert.Contains("dotnet_diagnostic.SEAM002.severity = error", editor);

        Assert.True(typeof(AdapterAttribute).IsSealed);
        Assert.True(typeof(CompositionRootAttribute).IsSealed);
    }

    [Fact]
    public void Only_the_git_composition_root_names_the_real_git()
    {
        var src = Path.Combine(OutsideCallRuleTests.Repo(), "src");
        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => Path.GetFileName(f) is not ("GitRunner.cs" or "ProcessGit.cs"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"ProcessGit\.Shared|GitRunner\.(On|Run|Read|RunWith|RunWithInput)\b|IGit\?\s+\w+|IGit\s+\w+\s*=\s*null"))
            .Select(f => Path.GetRelativePath(src, f)).ToList();
        Assert.True(offenders.Count == 0, "these reach the real git themselves: " + string.Join(", ", offenders));
    }

    [Fact]
    public void SEAM001_has_no_baseline_left_so_a_new_static_hook_is_a_plain_error()
    {
        var repo = OutsideCallRuleTests.Repo();
        var text = File.ReadAllText(Path.Combine(repo, "src", ".editorconfig"));
        Assert.DoesNotContain("# count SEAM001", text);
        Assert.DoesNotContain("SEAM001.severity", text);
    }
}