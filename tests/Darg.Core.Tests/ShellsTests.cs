using Darg.Core;

namespace Darg.Core.Tests;

public class ShellsTests
{
    [Fact]
    public void WslListIsUtf16NoiseFreeAndSkipsDockersOwn()
    {
        // wsl --list --quiet read as the wrong encoding leaves NULs; Docker Desktop's distros aren't for people
        var list = Shells.ParseWslList("Ubuntu\0\r\n\0docker-desktop\r\ndocker-desktop-data\r\nDebian\r\n\r\n");
        Assert.Equal(["Ubuntu", "Debian"], list);
    }

    [Fact]
    public void UnixShellsKeepFirstOfEachNameAndDropNonInteractive()
    {
        string[] present = ["/opt/homebrew/bin/fish", "/bin/zsh", "/bin/bash", "/usr/bin/bash", "/bin/sh", "/usr/sbin/nologin"];
        var list = Shells.ParseUnixShells(
            ["/opt/homebrew/bin/fish", "/bin/sh", "/bin/zsh", "/bin/bash", "/usr/bin/bash", "/usr/sbin/nologin", "/bin/tcsh"],
            present.Contains);
        Assert.Equal(["/opt/homebrew/bin/fish", "/bin/zsh", "/bin/bash"], list);
    }

    [Fact]
    public void OnlyShIsStillAShell() =>
        Assert.Equal(["/bin/sh"], Shells.ParseUnixShells(["/bin/sh", "/usr/sbin/nologin"], _ => true));

    [Theory]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe", "-NoLogo|-NoExit|-Command|npm run dev")]
    [InlineData(@"C:\Windows\System32\cmd.exe", "/K|npm run dev")]
    [InlineData(@"C:\Program Files\Git\bin\bash.exe", "--login|-c|npm run dev; exec bash --login -i")]
    [InlineData(@"C:\Windows\System32\wsl.exe", "-d|Ubuntu|--|bash|-c|npm run dev; exec bash -l")]
    [InlineData("/bin/zsh", "-l|-c|npm run dev; exec zsh -i")]
    public void RunArgsLeaveTheShellOpen(string path, string expected)
    {
        IReadOnlyList<string> args = Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).ToLowerInvariant() switch
        {
            "bash" => ["--login", "-i"], "wsl" => ["-d", "Ubuntu"], "zsh" => ["-l"], "cmd" => [], _ => ["-NoLogo"],
        };
        Assert.Equal(expected, string.Join("|", new ShellInfo("x", path, args).RunArgs("npm run dev")));
    }

    [Fact]
    public void ThisMachineHasAShellAndPickFallsBackToIt()
    {
        // wsl.exe, where there is one, is asked through the starter: here it lists no distros and ends
        var starter = new FakeProcessStarter { Script = p => p.Exit(0) };
        var all = Shells.Detect(starter);
        Assert.NotEmpty(all);
        Assert.Equal(all[0].Name, Shells.Pick(all, "no such shell").Name);
    }

    [Fact]
    public void Wsl_distros_come_from_what_the_starter_says_wsl_listed()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"))) return;
        var starter = new FakeProcessStarter { Script = p => { p.Say("Ubuntu"); p.Say("docker-desktop"); p.Exit(0); } };
        var all = Shells.Detect(starter);
        Assert.Contains(all, s => s.Name == "Ubuntu (WSL)");
        Assert.DoesNotContain(all, s => s.Name.StartsWith("docker-desktop"));
        var wsl = Assert.Single(starter.Started);
        Assert.Equal(["--list", "--quiet"], wsl.Spec.Args);
        Assert.Equal(System.Text.Encoding.Unicode, wsl.Spec.OutputEncoding);
    }

    [Fact]
    public void A_wsl_that_cannot_start_lists_no_distros()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"))) return;
        var starter = new FakeProcessStarter { StartFails = new System.ComponentModel.Win32Exception("no wsl") };
        Assert.DoesNotContain(Shells.Detect(starter), s => s.Name.EndsWith("(WSL)"));
    }

    [Fact]
    public void A_wsl_that_never_answers_is_killed_after_three_seconds_and_lists_no_distros()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"))) return;
        var starter = new FakeProcessStarter(); // never says anything, never ends
        Assert.DoesNotContain(Shells.Detect(starter), s => s.Name.EndsWith("(WSL)"));
        Assert.True(Assert.Single(starter.Started).Killed);
    }
}
