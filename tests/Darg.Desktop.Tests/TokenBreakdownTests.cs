using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0249: a click on the usage bar opens where the tokens went: every agent turn's tokens filed under its
/// project, agent, kind, card and the queue that started its card, heaviest first.</summary>
public class TokenBreakdownTests
{
    static void Click(Visual c)
    {
        var top = TopLevel.GetTopLevel(c)!;
        var at = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)!.Value;
        HeadlessWindowExtensions.MouseMove(top, at);
        HeadlessWindowExtensions.MouseDown(top, at, Avalonia.Input.MouseButton.Left);
        HeadlessWindowExtensions.MouseUp(top, at, Avalonia.Input.MouseButton.Left);
    }

    static string? Shot(DargApp app, Control inPopup, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        if (TopLevel.GetTopLevel(inPopup) is not { } top || top.CaptureRenderedFrame() is not { } frame) return null;
        var path = Path.Combine(app.Folder, name + ".png");
#pragma warning disable CS0618 // a plain PNG is all this needs
        frame.Save(path);
#pragma warning restore CS0618
        return path;
    }

    [AvaloniaFact]
    public async Task Clicking_the_usage_bar_shows_the_tokens_by_project_agent_queue_and_card_and_a_card_row_opens_it()
    {
        using var app = DargApp.Make();
        var queued = app.Card("a queued card", "Backlog");
        var byHand = app.Card("a card worked by hand", "Backlog");
        await app.Start();
        // the bar shows once a reading is in, as after any agent's turn on the real CLI
        UsageMeter.Shared.Report(new UsageLimited("allowed", null, null)
        {
            Windows = [new(UsageWindow.FiveHour, 0.42, DateTimeOffset.Now.AddHours(3), "allowed"), new(UsageWindow.Week, 0.3, DateTimeOffset.Now.AddDays(4), "allowed")],
        });

        await app.Api("queue-new", new { project = "proj", name = "Night", cards = new[] { queued.Id }, flow = "none" });
        await app.Api("queue-run", new { project = "proj", queue = "Night" });
        await app.Api("work-on", new { project = "proj", card = byHand.Id });
        List<TokenEntry> Filed() => TokenLedger.Shared.Since(DateTimeOffset.MinValue);
        await app.Until(() => Filed().Any(e => e.Card == queued.Id) && Filed().Any(e => e.Card == byHand.Id), "both card agents' turns in the ledger");

        // each turn is filed under who used it; fake claude's turns add 7000 tokens each
        var q = Filed().First(e => e.Card == queued.Id);
        Assert.Equal(("proj", "Proj", AgentPurposes.Work, "Night", 7000L), (q.Project, q.ProjectName, q.Kind, q.Queue, q.Tokens));
        var h = Filed().First(e => e.Card == byHand.Id);
        Assert.Null(h.Queue); // worked by hand, not by the queue
        Assert.True(Directory.EnumerateFiles(app.Home, TokenLedger.FileName, SearchOption.AllDirectories).Any(), "the ledger is a file in the instance");

        // a click on the bar opens the breakdown, read as it opens
        var bar = app.Window.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Claude usage");
        Assert.True(bar.IsEffectivelyVisible, "the usage bar shows");
        Click(bar);
        var flyout = (Flyout)bar.Flyout!;
        await app.Until(() => flyout.IsOpen, "the breakdown to open");
        var breakdown = app.Main.Usage.Breakdown;
        await app.Until(() => !breakdown.Loading && breakdown.Groups.Count > 0, "the breakdown to read the ledger");
        var content = (Control)flyout.Content!;
        Assert.Same(breakdown, content.DataContext);

        TokenGroupViewModel Group(string by) => breakdown.Groups.Single(g => g.By == by);
        Assert.Equal("Proj", Assert.Single(Group(TokenBreakdown.ByProject).Rows).Label);
        Assert.Equal([queued.Id, byHand.Id], Group(TokenBreakdown.ByCard).Rows.Select(r => r.Row.Key).Order());
        Assert.Equal(["Night", "Not started by a queue"], Group(TokenBreakdown.ByQueue).Rows.Select(r => r.Label));
        Assert.Contains(Group(TokenBreakdown.ByCard).Rows, r => r.Label == $"{queued.Id} a queued card");
        Assert.Equal(2, Group(TokenBreakdown.ByAgent).Rows.Count);
        Assert.All(Group(TokenBreakdown.ByAgent).Rows, r => Assert.Contains("card work", r.Detail));
        Assert.Contains("tokens in", breakdown.Summary);
        // drawn: the rows are on screen in the flyout, each with its share
        await DargApp.Settle();
        var shown = content.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("Where the tokens went", shown);
        Assert.Contains("Night", shown);
        Assert.Contains($"{queued.Id} a queued card", shown);
        Assert.Contains(shown, t => t is not null && t.EndsWith('%'));
        Shot(app, content, "token-breakdown");

        // the week reads again, with the same turns
        breakdown.Period = breakdown.Periods.Single(p => p.Key == TokenBreakdown.Week);
        await app.Until(() => !breakdown.Loading && breakdown.Groups.Any(g => g.By == TokenBreakdown.ByCard && g.Rows.Count == 2), "the week's breakdown");

        // a card's row opens the card's panel, and the breakdown closes
        var row = content.GetVisualDescendants().OfType<Button>().First(b => b.DataContext is TokenRowViewModel { By: TokenBreakdown.ByCard } r && r.Row.Key == queued.Id);
        Click(row);
        await app.Until(() => !flyout.IsOpen, "the breakdown to close");
        await app.Until(() => app.Board.Editor?.CardId == queued.Id, "the card's panel to open");

        // the API says the same, for Fettle and the phone
        var api = JsonNode.Parse(await app.Api("token-use", new { by = "queue" }))!;
        Assert.Equal("Night", (string?)api["groups"]!["queue"]![0]!["key"]);
        Assert.Equal("", app.Crashes());
    }

    /// <summary>A resumed claude process carries its token totals on from the conversation file's last <c>cost-state</c>
    /// line, which it writes only on a clean exit (the real CLI does, measured on 2.1.326; fake claude does too). Each turn
    /// after a resume must be filed as that turn alone: after an idle close (a clean exit), and after Darg closes or
    /// crashes (the process killed, no line written), twice, when the process carries on from the older line.</summary>
    [AvaloniaFact]
    public async Task A_resumed_agent_files_each_turn_alone_not_the_whole_conversation_again()
    {
        var before = IdleClose.Limit;
        try
        {
            using var app = DargApp.Make();
            await app.Start();
            IdleClose.Limit = TimeSpan.FromMilliseconds(800); // after Start, which reads the instance's setting
            var a = app.Agents.Start("say hello", app.Repo, name: "a long chat");
            var id = a.Id;
            List<TokenEntry> Filed() => [.. TokenLedger.Shared.Since(DateTimeOffset.MinValue).Where(e => e.Agent == id)];
            List<JsonObject> Starts() => [.. app.ClaudeCalls().Where(c => (string?)c["kind"] == "start")];
            await app.Until(() => Filed().Count == 1, "the first turn in the ledger");

            // closed while idle (stdin closed: a clean exit writes cost-state), then carried on with a message
            await app.Until(() => a.State == AgentState.Saved, "the idle limit to close it");
            IdleClose.Limit = TimeSpan.Zero;
            a.Compose = "and again";
            a.SendCommand.Execute(null);
            await app.Until(() => Starts().Count == 2 && a.State == AgentState.Idle, "the resumed turn to end");

            // Darg closes or crashes with the process killed, so no cost-state is written for this process's turn: the
            // next resume carries on from the line the idle close wrote. Twice: the second carries on from it too.
            foreach (var (n, text) in new[] { (3, "once more"), (4, "and once more") })
            {
                var pid = (int)Starts()[^1]["pid"]!;
                try { System.Diagnostics.Process.GetProcessById(pid).Kill(); } catch (ArgumentException) { }
                await app.Reopen();
                var again = app.Agents.Agents.Single(x => x.Id == id);
                again.Compose = text;
                again.SendCommand.Execute(null);
                await app.Until(() => Starts().Count == n && again.State == AgentState.Idle, $"turn {n} after a restart to end");
                Dispatcher.UIThread.RunJobs();
            }

            Assert.All(Starts().Skip(1), c => Assert.Contains("--resume", c["args"]!.AsArray().Select(x => (string)x!)));
            // fake claude adds 7000 tokens and $0.01 a turn: each turn is that, however much the conversation has used
            Assert.Equal([7000L, 7000L, 7000L, 7000L], Filed().Select(e => e.Tokens));
            Assert.All(Filed(), e => Assert.Equal(0.01, e.Cost, 6));
            Assert.Equal("", app.Crashes());
        }
        finally { IdleClose.Limit = before; }
    }
}
