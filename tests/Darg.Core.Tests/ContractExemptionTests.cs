#pragma warning disable RS0030 // contract test of the repository's own source files, which are the thing under test
using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

public class ContractExemptionTests
{
    static readonly Regex Reason = new(@"//\s*contract test of \S.{10,}", RegexOptions.CultureInvariant);

    static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    static bool SwitchesOff(string line) =>
        line.TrimStart().StartsWith("#pragma warning disable", StringComparison.Ordinal)
        && (line.Contains("RS0030", StringComparison.Ordinal) || line.Contains("SEAM001", StringComparison.Ordinal));

    [Fact]
    public void A_test_file_that_switches_off_the_banned_call_rules_says_which_real_adapter_it_pins()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Darg.Core.Tests", "Darg.Desktop.Tests" })
            foreach (var file in Files(Path.Combine(Repo(), "tests", project)))
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!SwitchesOff(lines[i])) continue;
                    if (i != 0) bad.Add($"{Path.GetFileName(file)}:{i + 1} is not the file's first line");
                    else if (!Reason.IsMatch(lines[i])) bad.Add($"{Path.GetFileName(file)}:1 has no `// contract test of <the real adapter>, which …` reason");
                }
            }
        Assert.True(bad.Count == 0, string.Join(Environment.NewLine, bad));
    }

    [Fact]
    public void The_app_projects_have_no_pragma_for_the_banned_call_rules()
    {
        var found = new List<string>();
        foreach (var project in new[] { "Darg.Core", "Darg.Desktop" })
            foreach (var file in Files(Path.Combine(Repo(), "src", project)))
                if (File.ReadLines(file).Any(SwitchesOff)) found.Add(Path.GetRelativePath(Repo(), file));
        Assert.True(found.Count == 0, "a call that has to stay goes in the baseline or an adapter: " + string.Join(", ", found));
    }
}
