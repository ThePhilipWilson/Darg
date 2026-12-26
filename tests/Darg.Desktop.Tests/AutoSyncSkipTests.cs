using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class AutoSyncSkipTests
{
    static (AutoSync Sync, Func<int> Rounds) Held(TwoMachines m, ManualResetEventSlim checking, ManualResetEventSlim release)
    {
        var sync = new AutoSync(Darg.Core.Platform.Adapters.DiskFileStore.Instance, AutoSync.Timings.Default with { Every = TimeSpan.FromHours(1), Gap = TimeSpan.Zero, Quiet = TimeSpan.FromMilliseconds(100), CardWait = TimeSpan.FromMinutes(1) })
        {
            ChangesIn = (_, _) => { checking.Set(); release.Wait(TimeSpan.FromSeconds(60)); return false; },
        };
        var rounds = 0;
        sync.Add(new AutoSync.Target("proj", m.Pc.Darg, DargRemote.Branch, () =>
        {
            Interlocked.Increment(ref rounds);
            return (SyncRound.Run(new SyncRequest(m.Pc.Darg, m.Pc.Mark, Darg.Core.Git.Adapters.HubClis.Real, DargRemote.Branch) { On = false }), "");
        }));
        return (sync, () => Volatile.Read(ref rounds));
    }

    static async Task AtCheck(TwoMachines m, AutoSync sync, ManualResetEventSlim checking)
    {
        m.Pc.Write("notes/a.md", "a note");
        await DargApp.Wait(() => checking.IsSet, "the change round at its check for changes");
        Assert.True(sync["proj"]!.Running);
    }

    [AvaloniaFact]
    public async Task A_focus_during_a_change_round_s_check_still_gets_a_round()
    {
        using var m = new TwoMachines();
        using var checking = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var (sync, rounds) = Held(m, checking, release);
        using var _ = sync;
        await AtCheck(m, sync, checking);

        sync.Poke("proj", AutoSync.Trigger.Focus);
        release.Set();

        await DargApp.Wait(() => rounds() == 1 && !sync["proj"]!.Running, "a round after the skipped change round");
    }

    [AvaloniaTheory]
    [InlineData(1, SyncKind.Synced)]
    [InlineData(5, SyncKind.CantPush)]
    public async Task A_round_that_throws_still_ends_and_counts(int throws, SyncKind kind)
    {
        using var m = new TwoMachines();
        var calls = 0;
        using var sync = new AutoSync(Darg.Core.Platform.Adapters.DiskFileStore.Instance, AutoSync.Timings.Default with { Every = TimeSpan.FromHours(1), Gap = TimeSpan.Zero, Quiet = TimeSpan.FromHours(1) });
        sync.Add(new AutoSync.Target("proj", m.Pc.Darg, DargRemote.Branch, () =>
        {
            if (Interlocked.Increment(ref calls) <= throws) throw new IOException("a file is held");
            return (SyncRound.Run(new SyncRequest(m.Pc.Darg, m.Pc.Mark, Darg.Core.Git.Adapters.HubClis.Real, DargRemote.Branch) { On = false }), "");
        }));

        sync.Poke("proj", AutoSync.Trigger.Focus);
        var t = sync["proj"]!;
        await DargApp.Wait(() => t.Rounds == 1 && !t.Running, "the round to end");
        Assert.NotNull(t.State);
        if (kind == SyncKind.CantPush) Assert.Contains("a file is held", t.State!.Reason);
        else Assert.NotEqual(SyncKind.CantPush, t.State!.Kind);
    }

    [AvaloniaFact]
    public async Task A_card_made_during_a_change_round_s_check_waits_for_a_round_that_pulls()
    {
        using var m = new TwoMachines();
        using var checking = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var (sync, rounds) = Held(m, checking, release);
        using var _ = sync;
        await AtCheck(m, sync, checking);

        var before = sync.BeforeCard("proj");
        release.Set();

        await DargApp.Wait(() => before.IsCompleted, "the wait before the card to end");
        Assert.Equal(1, rounds());
    }
}
