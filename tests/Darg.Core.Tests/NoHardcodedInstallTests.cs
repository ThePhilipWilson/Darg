using Xunit;

namespace Darg.Core.Tests;

public class NoHardcodedInstallTests
{
    static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        return d!.FullName;
    }

    [Fact]
    public void Docs_and_tools_have_no_fixed_install_path_or_outside_project()
    {
        var root = Root();
        var files = new[] { Path.Combine(root, "CLAUDE.md"), Path.Combine(root, "src", "Darg.Core", "Updater.cs") }
            .Concat(Directory.GetFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
            .Concat(Directory.GetFiles(Path.Combine(root, "tools"), "*.ps1"));
        var bad = new List<string>();
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            if (text.Contains("D:" + (char)92 + "Apps", StringComparison.OrdinalIgnoreCase)) bad.Add(f + ": fixed install path");
            if (text.Contains("Tim's Tat" + "ty") || text.Contains("what Tim wants")) bad.Add(f + ": Tim's board app");
        }
        Assert.True(bad.Count == 0, "Rule: a fixed install path or another project's name must not be committed (this repo is public; use the stand-ins in CLAUDE.md, docs/rules.md). Found: " + string.Join("; ", bad));
    }
}
