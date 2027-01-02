#pragma warning disable RS0030 // contract test of the repository's own source files, which are the thing under test
using System.Text.RegularExpressions;

namespace Darg.Core.Tests;

/// <summary>
/// WOR-0628: every process Darg starts is windowless. A ProcessStartInfo that leaves CreateNoWindow off, or that
/// shell-executes, opens a console window over whatever Philip is doing (WOR-0626 could not reproduce one, so this
/// holds the line). The live counterpart is tools/console-windows.ps1.
/// </summary>
public class WindowlessProcessStartTests
{
    /// <summary>Files whose starts may be visible, each with why. Anything else must be windowless.</summary>
    static readonly Dictionary<string, string> Visible = new(StringComparer.OrdinalIgnoreCase)
    {
        // Opens a file, folder or URL in the user's own app: UseShellExecute is the point, and the window is theirs.
        ["src/Darg.Core/Adapters/SystemShellOpen.cs"] = "user-visible launches: Open() shell-executes a target, Launch() shows a window when the spec says not Hidden",
        // Hands an agent's child the shared console instead of a hidden one of its own (WOR-0327).
        ["src/Darg.Core/Adapters/SharedConsole.cs"] = "Use() turns CreateNoWindow off so the child joins the shared console, which is itself started windowless",
    };

    static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Darg.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    static readonly Regex Construct = new(@"new\s+(?:System\.Diagnostics\.)?ProcessStartInfo\s*[({]|ProcessStartInfo\s+\w+\s*=\s*new\s*[({]", RegexOptions.CultureInvariant);
    static readonly Regex NoWindow = new(@"\bCreateNoWindow\s*=\s*true\b", RegexOptions.CultureInvariant);
    static readonly Regex NoShell = new(@"\bUseShellExecute\s*=\s*false\b", RegexOptions.CultureInvariant);
    static readonly Regex Windowed = new(@"\bCreateNoWindow\s*=\s*false\b|\bUseShellExecute\s*=\s*true\b", RegexOptions.CultureInvariant);

    /// <summary>Line numbers of ProcessStartInfo constructions in <paramref name="source"/> whose own statement does
    /// not set both CreateNoWindow = true and UseShellExecute = false, or that turn either the other way.</summary>
    public static List<int> Offenders(string source)
    {
        var bad = new List<int>();
        foreach (Match m in Construct.Matches(source))
        {
            var lineStart = source.LastIndexOf('\n', m.Index) + 1;
            if (source.AsSpan(lineStart, m.Index - lineStart).TrimStart().StartsWith("//")) continue;
            var text = Statement(source, m.Index);
            if (!NoWindow.IsMatch(text) || !NoShell.IsMatch(text) || Windowed.IsMatch(text))
                bad.Add(source.Take(m.Index).Count(c => c == '\n') + 1);
        }
        return bad;
    }

    // From the construction to the end of its statement (a ';' at the same depth), or to the bracket that closes
    // whatever it sits inside (new ProcessStartInfo(..) { .. } passed straight to Process.Start).
    static string Statement(string s, int from)
    {
        var depth = 0;
        for (var i = from; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') { if (--depth < 0) return s[from..i]; }
            else if (c == ';' && depth == 0) return s[from..i];
        }
        return s[from..];
    }

    [Fact]
    public void Every_ProcessStartInfo_in_src_is_windowless_unless_it_is_a_listed_visible_start()
    {
        var repo = Repo();
        var bad = new List<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(repo, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var sep = Path.DirectorySeparatorChar;
            if (f.Contains($"{sep}obj{sep}") || f.Contains($"{sep}bin{sep}")) continue;
            var rel = Path.GetRelativePath(repo, f).Replace('\\', '/');
            if (Visible.ContainsKey(rel)) continue;
            foreach (var line in Offenders(File.ReadAllText(f))) bad.Add($"{rel}:{line}");
        }
        Assert.True(bad.Count == 0,
            "A ProcessStartInfo here does not set CreateNoWindow = true with UseShellExecute = false, so it can open a console window. " +
            "Set both, or, if the start is meant to be visible, add the file to Visible with the reason:\n  " + string.Join("\n  ", bad));
    }

    [Fact]
    public void The_visible_list_names_only_files_that_still_have_a_visible_start()
    {
        var repo = Repo();
        foreach (var rel in Visible.Keys)
        {
            var path = Path.Combine(repo, rel);
            Assert.True(File.Exists(path), $"{rel} is on the visible list but is gone");
            var text = File.ReadAllText(path);
            Assert.True(Windowed.IsMatch(text) || text.Contains("CreateNoWindow = spec.Hidden", StringComparison.Ordinal),
                $"{rel} no longer has a visible start; take it off the list so it is scanned");
        }
    }

    [Theory]
    [InlineData("var p = new ProcessStartInfo(\"git\") { RedirectStandardOutput = true };")]
    [InlineData("var p = new ProcessStartInfo(\"git\") { UseShellExecute = false };")]
    [InlineData("var p = new ProcessStartInfo(\"git\") { CreateNoWindow = true };")]
    [InlineData("var p = new ProcessStartInfo(\"git\") { UseShellExecute = true, CreateNoWindow = true };")]
    [InlineData("var p = new ProcessStartInfo(\"git\") { UseShellExecute = false, CreateNoWindow = false };")]
    [InlineData("Process.Start(new ProcessStartInfo(\"cmd.exe\", \"/c dir\") { RedirectStandardOutput = true });")]
    [InlineData("ProcessStartInfo p = new() { FileName = \"git\" };")]
    public void The_scan_flags_a_start_that_is_not_windowless(string source) =>
        Assert.Single(Offenders(source));

    [Theory]
    [InlineData("var p = new ProcessStartInfo(\"git\") { UseShellExecute = false, CreateNoWindow = true };")]
    [InlineData("Process.Start(new ProcessStartInfo(\"cmd.exe\")\n{ CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });")]
    [InlineData("var psi = new System.Diagnostics.ProcessStartInfo(ps, \"-e\")\n{ UseShellExecute = false, CreateNoWindow = true };\nusing var p = Process.Start(psi)!;")]
    [InlineData("// new ProcessStartInfo(\"git\") in a comment\nvoid F(ProcessStartInfo psi) { }")]
    public void The_scan_passes_a_windowless_start_and_ignores_comments_and_parameters(string source) =>
        Assert.Empty(Offenders(source));
}
