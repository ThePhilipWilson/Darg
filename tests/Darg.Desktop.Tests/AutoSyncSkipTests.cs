using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0368: a change round (the quiet time after a change) ends at its check for changes when the folder has
/// nothing uncommitted, having fetched nothing. A focus, or a card being made, while one is at that check used to give way
/// to it as to a round that pulls, so no round ran: SyncLineTests' focus round never came, and a card could be numbered
/// without the pull. Now each queues one more round after it.</summary>
public class AutoSyncSkipTests
{
    /// <summary>An AutoSync whose change check is held until <paramref name="release"/> is set, then says nothing changed;
    /// its one target counts the rounds that really ran.</summary>
    static (AutoSync Sync, Func<int> Rounds) Held(TwoMachines m, ManualResetEventSlim checking, ManualResetEventSlim release)
    {
        var sync = new AutoSync(AutoSync.Timings.Default with { Every = TimeSpan.FromHours(1), Gap = TimeSpan.Zero, Quiet = TimeSpan.FromMilliseconds(100), CardWait = TimeSpan.FromMinutes(1) })
        {
            ChangesIn = (_, _) => { checking.Set(); release.Wait(TimeSpan.FromSeconds(60)); return false; },
        };
        var rounds = 0;
        sync.Add(new AutoSync.Target("proj", m.Pc.Darg, DargRemote.Branch, () =>
        {
            Interlocked.Increment(ref rounds);
            return (SyncRound.Run(new SyncRequest(m.Pc.Darg, DargRemote.Branch) { On = false }), "");
        }));
        return (sync, () => Volatile.Read(ref rounds));
    }

    /// <summary>A change in the folder starts a change round once the quiet time is up; wait until it is at its check.</summary>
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
