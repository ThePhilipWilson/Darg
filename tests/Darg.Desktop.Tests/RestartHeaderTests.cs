using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0242: the installed copy's header said only ⟳, as like the live copy's ⟳ live as made no difference, so a
/// finished card that never reached it (the installed copy doesn't hot reload) was a surprise. The header now names the copy,
/// and the installed one looks at its repo again on its own, so work that lands there shows as • without opening the menu.</summary>
public class RestartHeaderTests
{
    /// <summary>An install folder published from a repo: source.txt naming it, and the stamp of the source it was built from.</summary>
    static (string install, string repo, string src) Installed()
    {
        var root = Path.Combine(Path.GetTempPath(), "darg-restart-" + Guid.NewGuid().ToString("N")[..8]);
        var repo = Path.Combine(root, "repo");
        var src = Path.Combine(repo, "src", "Darg.Desktop");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "Darg.Desktop.csproj"), "<Project/>");
        var install = Path.Combine(root, "install");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, Updater.SourceFile), repo);
        File.WriteAllText(Path.Combine(install, Updater.StampFile), Updater.SourceStamp(repo).ToString());
        return (install, repo, src);
    }

    [AvaloniaFact]
    public async Task The_installed_copy_says_so_and_shows_changes_landing_in_its_repo_without_the_menu()
    {
        var (install, _, src) = Installed();
        var vm = new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => [], () => { }, new FakeProcessStarter(), install);

        Assert.Equal("installed", vm.CopyName);
        Assert.Equal("⟳ installed", vm.HeaderLabel);
        Assert.Contains("doesn't hot reload", vm.HeaderTip);
        Assert.Contains("doesn't hot reload", vm.SourceNote);

        // a card agent merges into the repo: the next look marks the header, with no menu opened
        var file = Path.Combine(src, "New.cs");
        File.WriteAllText(file, "class New {}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        await vm.CheckSource();

        Assert.True(vm.HasChanges);
        Assert.Equal("⟳ installed •", vm.HeaderLabel);
        Assert.Contains("has changes this copy doesn't", vm.HeaderTip);
    }

    [AvaloniaFact]
    public void A_live_copy_and_a_debug_copy_are_named_too()
    {
        var (install, _, _) = Installed();
        var live = new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => [], () => { }, new FakeProcessStarter(), install, new LiveCopy(install, "main", "live.ps1", null));
        Assert.Equal("live", live.CopyName);
        Assert.StartsWith("⟳ live", live.HeaderLabel);

        var bare = Path.Combine(Path.GetTempPath(), "darg-restart-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(bare);
        var debug = new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => [], () => { }, new FakeProcessStarter(), bare);
        Assert.Equal("debug", debug.CopyName);
        Assert.Equal("⟳ debug", debug.HeaderLabel);
        Assert.Contains("doesn't hot reload", debug.HeaderTip);
    }

    [AvaloniaFact]
    public void A_restart_with_agents_mid_turn_says_work_agents_carry_on()
    {
        var (install, _, _) = Installed();
        var vm = new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => ["\"RS-0001 work\""], () => { }, new FakeProcessStarter(), install);
        vm.Refresh();
        Assert.Contains("carry on by themselves", vm.Warning);
    }

    [AvaloniaFact]
    public async Task The_app_under_test_names_itself_a_debug_copy_in_the_header()
    {
        using var app = DargApp.Make();
        await app.Start();
        var button = app.Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RestartButton");
        Assert.Equal("⟳ debug", button.Content);
        Assert.Contains("debug copy", ToolTip.GetTip(button) as string);
        app.Shot("header");
    }

    /// <summary>WOR-0260: the live copy rebuilds the installed one on a schedule, and its ⟳ menu says how often, when it last
    /// looked and rebuilt, and when it looks next; the installed copy is left alone while it is open.</summary>
    [AvaloniaFact]
    public async Task The_live_copy_rebuilds_the_installed_copy_on_a_schedule_and_says_when()
    {
        var (install, repo, src) = Installed();
        var log = Path.Combine(Path.GetDirectoryName(install)!, "instance", "installed-rebuild.log");
        var open = false; var builds = 0;
        Task<string?> Build(string r, string staging, Action<string>? progress, CancellationToken ct)
        {
            builds++;
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "Darg.Desktop.dll"), "new");
            Updater.WriteStamp(staging, Updater.SourceStamp(r));
            return Task.FromResult<string?>(null);
        }
        var setup = new RestartViewModel.RebuildSetup(() => install, log, 60, _ => open, Build);
        var vm = new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => [], () => { }, new FakeProcessStarter(), install, new LiveCopy(install, "main", "live.ps1", null), setup);

        Assert.True(vm.RebuildsInstalled);
        Assert.Contains("every hour", vm.RebuildNote);
        Assert.Contains("Next look at", vm.RebuildNote);

        // not due yet straight after starting: nothing is built
        var file = Path.Combine(src, "New.cs");
        File.WriteAllText(file, "class New {}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        await vm.RebuildTick(DateTime.Now);
        Assert.Equal(0, builds);

        // due, but the installed copy is open: skipped, said, and nothing built
        open = true;
        await vm.RebuildTick(DateTime.Now + InstalledRebuild.StartGrace + TimeSpan.FromSeconds(1));
        Assert.Equal(0, builds);
        Assert.Contains("skipped, the installed copy was open", vm.RebuildNote);
        Assert.Contains("Not rebuilt yet", vm.RebuildNote);

        // the next look an hour on finds it closed and rebuilds it
        open = false;
        await vm.RebuildTick(DateTime.Now.AddMinutes(30));
        Assert.Equal(0, builds); // within the hour since the last look
        await vm.RebuildTick(DateTime.Now.AddMinutes(61));
        Assert.Equal(1, builds);
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, "Darg.Desktop.dll")));
        Assert.Contains($"Last look at {DateTime.Now:HH:mm}: rebuilt", vm.RebuildNote);
        Assert.Equal(2, InstalledRebuild.Read(log).Count);

        // a live copy started again (dotnet watch restarts it) reads the last rebuild back from the log
        var again = new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => [], () => { }, new FakeProcessStarter(), install, new LiveCopy(install, "main", "live.ps1", null), setup);
        Assert.Equal(InstalledRebuild.Outcome.Rebuilt, again.LastRebuilt?.Outcome);
        Assert.Contains(": rebuilt", again.RebuildNote);

        // the installed and debug copies don't rebuild anything
        Assert.False(new RestartViewModel(TestServices.In(Sandbox.RunFolder), () => [], () => { }, new FakeProcessStarter(), install).RebuildsInstalled);
    }
}
