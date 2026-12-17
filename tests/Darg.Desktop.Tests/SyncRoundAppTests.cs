using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;

namespace Darg.Desktop.Tests;

public class SyncRoundAppTests
{
    [AvaloniaFact]
    public async Task A_report_written_on_the_other_machine_shows_in_Reports_after_a_round()
    {
        using var app = DargApp.Make();
        using var machines = new TwoMachines(Path.Combine(app.Folder, "sync"), app.Repo);
        await app.Start();
        Assert.Equal(machines.Pc.PathOf("reports"), app.Project.Reports!.Folder);

        const string name = "reports/20261201-1300-T-0042.md";
        machines.Mac.Write(name, "---\ncard: T-0042\ntitle: Written on the Mac\nagent: 0000000000\ncommits: \n" +
                                 "date: 2026-12-01 13:00\nread: false\n---\n\n## Asked\n\nIt.\n\n## Done\n\nDone.\n\n## Left\n\nNone\n");
        AutoSyncTests.MacSyncs(machines);

        var round = await Task.Run(() => machines.Pc.Round());

        Assert.Equal(SyncKind.Synced, round.State.Kind);
        Assert.Contains(name, round.Pulled);
        await app.Until(() => app.Project.Reports!.Reports.Any(r => r.Heading == "T-0042: Written on the Mac"), "the Mac's report in Reports");
        Assert.Equal(SyncKind.Synced, (await Task.Run(() => machines.Pc.Round())).State.Kind);
        Assert.Equal("", app.Crashes());
    }
}
