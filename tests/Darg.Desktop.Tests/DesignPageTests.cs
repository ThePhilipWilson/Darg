using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class DesignPageTests
{
    static IFileStore Disk => Darg.Core.Platform.Adapters.DiskFileStore.Instance;
    static string Folder(string path) { Disk.CreateDirectory(path); return path; }

    static string ProjectPlan() => """
        ---
        kind: project
        status: agreed
        ---
        # Proj

        Everything Proj is meant to become.

        ## Goals
        - One place for the work.

        ## Features
        - [Phone](phone.md): Proj on the phone.
        - Themes: colours to pick from.
        """;

    static string FeaturePlan(string madeId) => $"""
        ---
        kind: feature
        status: agreed
        board: Main
        parent: proj
        ---
        # Phone

        Proj on the phone, for answering what waits on me.

        ## Goals
        - Answer agents from the sofa.

        ## Not doing
        - Tablets.

        ## Questions

        ### How does the phone reach the PC?
        - **Tailscale** (recommended): nothing goes through anyone else's server.
        - **Home network only**: simplest, no use on the move.

        ## Design
        A thin client over the API.

        ## Cards

        ### {madeId}: Remote access
        TLS on its own port and a token per phone.
        **Where:** `src/Remote.cs`
        **Done when:** a paired phone calls the API and one without a token is refused.
        **Blocked by:** none

        ### Pairing in the app
        Scan the code and keep the token.
        **Where:** `src/Pair.cs`
        **Done when:** a paired phone keeps its token across restarts.
        **Blocked by:** {madeId}
        """;

    [AvaloniaFact]
    public async Task The_design_page_shows_a_plan_in_its_parts_takes_answers_and_links_its_cards()
    {
        {
            using var app = DargApp.Make();
            using var turns = app.HoldTurns();
            var made = app.Card("Remote access", "In Progress");
            var design = Folder(Path.Combine(app.Docs, "design"));
            Disk.WriteAllText(Path.Combine(design, "proj.md"), ProjectPlan());
            var phoneFile = Path.Combine(design, "phone.md");
            Disk.WriteAllText(phoneFile, FeaturePlan(made.Id).ReplaceLineEndings("\r\n"));
            await app.Start();
            await app.Api("work-on", new { project = "proj", card = made.Id });
            await app.Until(() => app.Agents.ForCard(made.Id) is not null, "an agent on the made card");

            await app.Api("show", new { project = "proj", section = "Design" });
            Assert.Equal(Section.Design, app.Project.Section);
            var d = app.Project.Design!;
            await app.Until(() => d.Tree.Count == 1 && d.Tree[0].Children.Count == 1, "the plan tree");
            Assert.Equal("Proj", d.Tree[0].Title);
            var phone = d.Tree[0].Children[0];
            Assert.Equal("Phone", phone.Title);
            Assert.Equal("0/2", phone.Progress);
            Assert.Equal("0/2", d.Tree[0].Progress);

            Assert.Equal("Proj", d.Page!.Title);
            Assert.True(d.Page.ShowFeatures);
            Assert.Equal(["Phone", "Themes"], d.Page.Features.Select(f => f.Title));
            d.Page.Features[0].OpenCommand.Execute(null);
            Assert.Same(phone, d.SelectedNode);

            var page = d.Page!;
            Assert.Equal("Phone", page.Title);
            Assert.Contains("sofa", page.Goals.Markdown);
            Assert.Contains("Tablets", page.NotDoing.Markdown);
            Assert.Contains("thin client", page.Design.Markdown);
            Assert.Contains("1 of 2 cards made, 0 done", page.Summary);
            Assert.Equal("building", page.State);
            Assert.Equal(["question"], page.Needs.Select(n => n.Kind));
            var q = Assert.Single(page.Questions);
            Assert.True(q.Asking);
            Assert.Equal("Tailscale (recommended)", q.Options[0].Label);

            Assert.Equal(2, page.Cards.Count);
            var row = page.Cards[0];
            Assert.True(row.Made);
            Assert.Equal("In Progress", row.Column);
            Assert.StartsWith("✦ ", row.Agent);
            var proposed = page.Cards[1];
            Assert.False(proposed.Made);
            Assert.Equal(3, proposed.Quality!.Stars);
            Assert.Equal($"waits on {made.Id}", proposed.Blockers);
            await AvaloniaSettle();
            app.Shot("design");
            var scroll = app.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "PageScroll");
            var parts = app.Window.GetVisualDescendants().OfType<StackPanel>().Single(s => s.Name == "PageParts");
            Assert.True(scroll.Viewport.Width > 500, $"the page's viewport is {scroll.Viewport.Width} wide at a 1400 px window");
            Assert.InRange(scroll.Viewport.Width - parts.Bounds.Width, 0, 40);

            q.Options[0].PickCommand.Execute(null);
            Assert.Contains($"**Answer:** Tailscale ({app.Env.UserName}, {app.Clock.GetLocalNow():yyyy-MM-dd})", Disk.ReadAllText(phoneFile));
            await app.Until(() => d.Page is { } p && p != page && p.Questions[0].Answered, "the page read again with the answer");
            Assert.False(d.Page!.Questions[0].Asking);
            Assert.Contains("Saved to phone.md.", d.Status);

            var before = Disk.ReadAllText(phoneFile);
            var goals = d.Page.Goals;
            goals.EditCommand.Execute(null);
            Assert.Equal("- Answer agents from the sofa.", goals.Draft);
            goals.Draft = "- Answer agents from anywhere.\n- Never miss a decision.";
            goals.SaveCommand.Execute(null);
            Assert.Equal(before.Replace("- Answer agents from the sofa.", "- Answer agents from anywhere.\r\n- Never miss a decision."), Disk.ReadAllText(phoneFile));
            await app.Until(() => d.Page!.Goals.Markdown.Contains("Never miss"), "the page read again with the new goals");
            await AvaloniaSettle();
            app.Shot("design-answered");

            d.Page!.Cards[0].OpenCommand.Execute(null);
            Assert.Equal(Section.Board, app.Project.Section);
            Assert.Equal("Remote access", app.Board.Editor?.Title);
            Assert.Equal("", app.Crashes());
        }
    }

    [AvaloniaFact]
    public async Task A_choice_an_agent_wrote_into_the_plan_shows_with_keep_and_change_and_the_log_lists_reports()
    {
        using var app = DargApp.Make();
        var first = app.Card("Remote access", "To Do");
        var second = app.Card("Pairing", "QA Ready");
        var design = Folder(Path.Combine(app.Docs, "design"));
        var file = Path.Combine(design, "phone.md");
        DargApp.Git(Path.GetDirectoryName(app.Docs)!, "init", "-q");
        Disk.WriteAllText(file, FeaturePlan(first.Id));
        Disk.WriteAllText(file, Disk.ReadAllText(file).Replace("### Pairing in the app", $"### {second.Id}: Pairing in the app"));
        await app.Start();

        await app.Api("work-on", new { project = "proj", card = first.Id });
        await app.Until(() => app.Prompts().Any(p => p.Contains("Work on this card")), "the card agent's prompt");
        var prompt = app.Prompts().First(p => p.Contains("Work on this card"));
        Assert.Contains("docs/design/phone.md", prompt);
        Assert.DoesNotContain(file.Replace('\\', '/'), prompt);
        Assert.Contains("decided by agent, " + first.Id, prompt);

        var agentsAnswer = $"**Answer:** Tailscale (decided by agent, {second.Id}, 2026-11-20)";
        Disk.WriteAllText(file, Disk.ReadAllText(file).TrimEnd() + "\n\n## Questions\n\n### Which relay?\n- **Tailscale** (recommended): none\n- **Own server**: more work\n\n" + agentsAnswer + "\n");
        var reports = ReportStore.FolderFor("proj", instanceFolder: app.Home);
        Disk.CreateDirectory(reports);
        Disk.WriteAllText(Path.Combine(reports, $"20261120-1200-{second.Id}.md"),
            $"---\ncard: {second.Id}\ntitle: Pairing in the app\nagent: a1\ncommits: abc1234\ndate: 2026-11-20 12:00\nread: false\n---\n## Asked\nx\n## Done\ny\n## Left\nNone\n");

        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Page is { } p && p.Title == "Phone" && p.Questions.Any(q => q.ByAgent), "the decided question on the page");
        var q = d.Page!.Questions.Single(x => x.ByAgent);
        Assert.Equal("Tailscale", q.Chosen);
        Assert.Equal(second.Id, q.DecidedCard);
        Assert.Contains(second.Id, q.DecidedText);
        Assert.Contains(d.Page.Log, r => r.Text.StartsWith(second.Id));
        var before = Disk.ReadAllText(file);
        d.Page.Log[0].OpenCommand.Execute(null);
        Assert.Equal(before, Disk.ReadAllText(file));

        Assert.Equal("Change", (string)Views.DesignView.ChangeLabel.Convert(q.Changing, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture)!);
        q.ChangeCommand.Execute(null);
        Assert.Equal("Cancel", (string)Views.DesignView.ChangeLabel.Convert(q.Changing, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture)!);
        q.Options.First(o => o.Label.StartsWith("Own server")).PickCommand.Execute(null);
        Assert.Contains("Own server", Disk.ReadAllText(file));
        await app.Until(() => app.Prompts().Any(p => p.Contains("Own server") && p.Contains("Which relay?")), "the card sent back with the new answer");
        Assert.Contains("sent back", d.Status);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_reload_asked_for_while_one_reads_runs_once_more_and_shows_the_newer_file()
    {
        using var app = DargApp.Make();
        var card = app.Card("Remote access", "In Progress");
        var design = Folder(Path.Combine(app.Docs, "design"));
        var file = Path.Combine(design, "phone.md");
        Disk.WriteAllText(file, FeaturePlan(card.Id));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Page is not null, "the plan page");
        using var read = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        d.AfterRead = () => { if (Interlocked.Increment(ref reads) == 1) { read.Set(); release.Wait(TimeSpan.FromSeconds(20)); } };
        d.Reload();
        Assert.True(await Task.Run(() => read.Wait(TimeSpan.FromSeconds(20))), "the first reload reading");
        Disk.WriteAllText(file, FeaturePlan(card.Id).Replace("A thin client over the API.", "A THICK client over the API."));
        d.Reload();
        release.Set();
        await app.Until(() => d.Page is { } p && p.Design.Markdown.Contains("THICK"), "the page showing the second state");
        Assert.True(Volatile.Read(ref reads) >= 2);
    }

    [AvaloniaFact]
    public async Task Keeping_an_agents_choice_puts_the_persons_name_on_it_and_sends_nothing_back()
    {
        using var app = DargApp.Make();
        var card = app.Card("Remote access", "QA Ready");
        var design = Folder(Path.Combine(app.Docs, "design"));
        var file = Path.Combine(design, "phone.md");
        Disk.WriteAllText(file, FeaturePlan(card.Id) + $"\n\n## Questions\n\n### Which relay?\n- **Tailscale**: none\n- **Own server**: more\n\n**Answer:** Tailscale (decided by agent, {card.Id}, 2026-11-20)\n");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Page is { } p && p.Questions.Any(x => x.ByAgent), "the decided question");
        var calls = app.ClaudeCalls().Count;
        d.Page!.Questions.Single(x => x.ByAgent).KeepCommand.Execute(null);
        await app.Until(() => d.Page is { } p && p.Questions.All(x => !x.ByAgent), "the question kept");
        Assert.Contains($"**Answer:** Tailscale ({app.Env.UserName}, {app.Clock.GetLocalNow():yyyy-MM-dd})", Disk.ReadAllText(file));
        Assert.DoesNotContain("decided by agent", Disk.ReadAllText(file));
        Assert.Equal(calls, app.ClaudeCalls().Count);
    }

    [AvaloniaFact]
    public async Task With_no_plans_the_page_says_where_they_go()
    {
        using var app = DargApp.Make();
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Loaded, "the plans read");
        Assert.True(d.Empty);
        Assert.Contains(Path.Combine(app.Docs, "design"), d.EmptyText);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Back_from_a_feature_plan_returns_to_the_plan_viewed_before_it()
    {
        using var app = DargApp.Make();
        var design = Folder(Path.Combine(app.Docs, "design"));
        Disk.WriteAllText(Path.Combine(design, "proj.md"), ProjectPlan());
        Disk.WriteAllText(Path.Combine(design, "phone.md"), FeaturePlan("WOR-9999"));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Page?.Title == "Proj", "the project plan on the page");
        await AvaloniaSettle();
        d.SelectedNode = d.Tree[0].Children[0];
        await app.Until(() => d.Page?.Title == "Phone", "the feature plan on the page");
        await AvaloniaSettle();

        app.Main.GoBack();
        await app.Until(() => d.Page?.Title == "Proj", "back on the project plan");
        Assert.Equal(Section.Design, app.Project.Section);
        app.Main.GoForward();
        await app.Until(() => d.Page?.Title == "Phone", "forward on the feature plan");
        Assert.Equal("", app.Crashes());
    }

    static string AndroidPlan(string extra = "", string notifyDone = "**Done when:** a decision shows on the phone within a minute.") => $"""
        ---
        kind: feature
        status: draft
        ---
        # Android app

        ## Goals
        - Answer agents from the sofa.
        {extra}
        ## Cards

        ### Pairing in the app
        Scan the code and keep the token so a phone stays paired, and show who is paired in Settings.
        **Where:** `src/Pair.cs`
        **Done when:** a paired phone keeps its token across restarts.
        **Blocked by:** Remote access

        ### Remote access
        TLS on its own port and a token per phone, so a phone on the home network can call the API and anything else is turned away.
        **Where:** `src/Remote.cs`
        **Done when:** a paired phone calls the API and one without a token is refused.

        ### Notifications
        Push what waits on me to the phone: a question from an agent, a card needing a decision, or a turn that ran long.
        **Where:** `src/Push.cs`
        {notifyDone}
        """.ReplaceLineEndings("\r\n");

    [AvaloniaFact]
    public async Task Plan_cards_makes_the_story_board_with_blockers_and_the_plan_holds_the_ids()
    {
        using var app = DargApp.Make();
        var design = Folder(Path.Combine(app.Docs, "design"));
        var file = Path.Combine(design, "android.md");
        Disk.WriteAllText(file, AndroidPlan());
        await app.Start();

        var made = System.Text.Json.Nodes.JsonNode.Parse(await app.Api("plan-cards", new { project = "proj", plan = "android" }))!;
        Assert.Equal("Android app", (string?)made["board"]);
        Assert.Equal(3, made["made"]!.AsArray().Count);
        var folder = Path.Combine(app.Boards, "Android app");
        var cards = BoardStore.ReadCards(DiskFileStore.Instance, folder).ToDictionary(c => c.Title);
        Assert.All(cards.Values, c => Assert.StartsWith("AND-", c.Id));
        Assert.Equal([cards["Remote access"].Id], cards["Pairing in the app"].BlockedBy);
        Assert.Empty(cards["Remote access"].BlockedBy);
        Assert.Equal(DargApp.Columns, BoardStore.Load(DiskFileStore.Instance, folder).Columns.Select(c => c.Name));
        var plan = PlanDoc.Load(file, DiskFileStore.Instance);
        Assert.Equal("agreed", plan.Status);
        Assert.Equal("Android app", plan.Board);
        Assert.Equal(cards.Values.Select(c => c.Id).Order(), plan.Cards.Select(c => c.Id).Order());

        await app.Until(() => app.Board.Boards.Contains("Android app"), "the Board section reading the new board");
        await app.Until(() => app.Project.Design!.Page is { HasProposed: false }, "the plan page reading its made cards");
        await app.Api("show", new { project = "proj", section = "Design" });
        app.Shot("plan-made");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("plan-cards", new { project = "proj", plan = "android" }));
        Assert.Contains("already", ex.Message);
        Assert.Equal(3, BoardStore.ReadCards(DiskFileStore.Instance, folder).Count);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_plan_with_two_designs_shows_the_fork_as_a_question_with_the_planners_pick_as_its_default()
    {
        using var app = DargApp.Make();
        var design = Folder(Path.Combine(app.Docs, "design"));
        var file = Path.Combine(design, "sync.md");
        Disk.WriteAllText(file, """
            ---
            kind: feature
            status: draft
            ---
            # Sync

            Keep two machines level.

            ## Goals
            - Switch machines without losing work.

            ## Questions

            ### Which design owns the state?
            - **One owner, the repo** (recommended): each file has one writer, so nothing merges.
            - **Both machines write**: faster to build, needs a merge for every clash.

            **Context:** the pick is the one where each piece of state has one owner.

            ## Design
            The repo owns the state.
            """.ReplaceLineEndings("\n"));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Page is { Title: "Sync" }, "the plan page");
        var q = Assert.Single(d.Page!.Questions);
        Assert.True(q.Asking);
        Assert.Equal("Which design owns the state?", q.Question);
        Assert.Equal(2, q.Options.Count);
        Assert.Equal("One owner, the repo (recommended)", q.Options[0].Label);
        Assert.Equal("Both machines write", q.Options[1].Label);
    }

    [AvaloniaFact]
    public async Task The_make_button_makes_the_ticked_cards_after_a_second_press_on_open_questions_and_refuses_a_thin_card()
    {
        using var app = DargApp.Make();
        var design = Folder(Path.Combine(app.Docs, "design"));
        var file = Path.Combine(design, "android.md");
        var question = "\n## Questions\n\n### Which port?\n- **A** (recommended): one\n- **B**: two\n";
        Disk.WriteAllText(file, AndroidPlan(question, notifyDone: "").ReplaceLineEndings("\n"));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Page is { Cards.Count: 3 }, "the plan page");
        var page = d.Page!;
        Assert.All(page.Cards, c => Assert.True(c.Ticked));
        Assert.Equal(3, page.MakeCount);
        Assert.Contains("Which port?", page.OpenQuestionsText);
        Assert.True(page.Cards.Single(c => c.Title == "Notifications").Quality!.Stars < 3);

        var thin = page.Cards.Single(c => c.Title == "Notifications");
        Assert.True(thin.HasCantMake);
        Assert.Contains("when it's done", thin.CantMakeText);
        Assert.Equal("Make the 2 that can be made", page.MakeText);
        Assert.Contains("1 of the 3 ticked can't be made", page.CantText);
        Assert.False(Disk.DirectoryExists(Path.Combine(app.Boards, "Android app")));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("plan-cards", new { project = "proj", plan = "android", confirm = "true" }));
        Assert.Contains("\"Notifications\"", refused.Message);
        Assert.Contains("ready: true", refused.Message);
        Assert.False(Disk.DirectoryExists(Path.Combine(app.Boards, "Android app")));

        thin.Ticked = false;
        Assert.False(thin.HasCantMake);
        Assert.False(page.Confirming);
        Assert.Equal(2, page.MakeCount);
        Assert.Equal("Make 2 cards", page.MakeText);
        page.MakeCardsCommand.Execute(null);
        Assert.Contains("still open", d.Status);
        Assert.False(Disk.DirectoryExists(Path.Combine(app.Boards, "Android app")));
        page.MakeCardsCommand.Execute(null);
        var cards = BoardStore.ReadCards(DiskFileStore.Instance, Path.Combine(app.Boards, "Android app")).ToDictionary(c => c.Title);
        Assert.Equal(["Pairing in the app", "Remote access"], cards.Keys.Order());
        Assert.Equal([cards["Remote access"].Id], cards["Pairing in the app"].BlockedBy);
        Assert.Contains("Made 2 cards", d.Status);
        await app.Until(() => d.Page is { } p && p.Cards.Count(c => c.Made) == 2 && !p.Cards.Single(c => c.Title == "Notifications").Made, "the page reading the made cards");
        Assert.Equal(0, d.Page!.MakeCount);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Needs_you_lists_what_waits_on_the_person_lands_on_each_and_the_tree_counts_it()
    {
        using var app = DargApp.Make();
        var asks = app.Card("Remote access", BoardStore.AttentionName,
            "TLS on its own port.\n\n## Decision\n\n**Question:** Ship it on port 47818?\n\n" +
            "- **Yes** (recommended) → done: it's free here.\n- **Pick another** → back: say which.\n\n**Context:** nothing else uses it.\n");
        var check = app.Card("Pairing", "QA Ready");
        var quietCard = app.Card("Quiet work", "To Do");
        var design = Folder(Path.Combine(app.Docs, "design"));
        Disk.WriteAllText(Path.Combine(design, "proj.md"), ProjectPlan());
        var phoneFile = Path.Combine(design, "phone.md");
        Disk.WriteAllText(phoneFile, $"""
            ---
            kind: feature
            status: agreed
            board: Main
            parent: proj
            ---
            # Phone

            ## Questions

            ### How does the phone reach the PC?
            - **Tailscale** (recommended): nothing goes through anyone else's server.
            - **Home network only**: simplest.

            ### Which relay?
            - **Tailscale**: none
            - **Own server**: more work

            **Answer:** Tailscale (decided by agent, {check.Id}, 2026-11-20)

            ## Cards

            ### {asks.Id}: Remote access
            TLS on its own port.

            ### {check.Id}: Pairing
            Scan the code.
            """);
        Disk.WriteAllText(Path.Combine(design, "quiet.md"), $"---\nkind: feature\nstatus: agreed\nboard: Main\n---\n# Quiet\n\n## Cards\n\n### {quietCard.Id}: Quiet work\nNothing waits.\n");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Tree.Count == 2 && d.Tree.Any(n => n.Children.Count == 1), "the plan tree");
        PlanNode Node(string title) => d.Tree.SelectMany(n => n.Children.Prepend(n)).Single(n => n.Title == title);

        Assert.Equal(4, Node("Phone").Needs);
        Assert.Equal(4, Node("Proj").Needs);
        Assert.Equal(0, Node("Quiet").Needs);
        Assert.False(Node("Quiet").HasNeeds);

        d.SelectedNode = Node("Phone");
        var page = d.Page!;
        Assert.Equal(["question", "agent's choice", "decision", "to check"], page.Needs.Select(n => n.Kind));
        Assert.Equal("How does the phone reach the PC?", page.Needs[0].Text);
        Assert.Contains("chose \"Tailscale\" for \"Which relay?\"", page.Needs[1].Text);
        Assert.Equal($"{asks.Id} Remote access asks: Ship it on port 47818?", page.Needs[2].Text);
        Assert.Contains($"{check.Id} Pairing is in QA Ready", page.Needs[3].Text);
        Assert.Equal("Needs you · 4", page.NeedsHeading);
        Assert.Contains("2 of 2 cards made, 0 done", page.Summary);
        Assert.Equal("building", page.State);
        await AvaloniaSettle();
        var strip = app.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NeedsStrip");
        Assert.True(strip.IsEffectivelyVisible);
        Assert.Equal(4, strip.GetVisualDescendants().OfType<Button>().Count());
        app.Shot("design-needs");

        d.SelectedNode = Node("Proj");
        Assert.Equal(4, d.Page!.Needs.Count);
        Assert.StartsWith("Phone: ", d.Page.Needs[0].Text);
        d.Page.Needs[0].OpenCommand.Execute(null);
        Assert.Equal("Phone", d.Page!.Title);
        Assert.True(d.Page.Questions.Single(q => q.Question == "How does the phone reach the PC?").Highlighted);
        d.Page.Needs[1].OpenCommand.Execute(null);
        Assert.True(d.Page.Questions.Single(q => q.Question == "Which relay?").Highlighted);
        Assert.False(d.Page.Questions.Single(q => q.Question == "How does the phone reach the PC?").Highlighted);
        await AvaloniaSettle();
        app.Shot("design-needs-lit");

        d.Page.Needs[2].OpenCommand.Execute(null);
        Assert.Equal(Section.Board, app.Project.Section);
        Assert.Equal("Remote access", app.Board.Editor?.Title);
        await app.Api("show", new { project = "proj", section = "Design" });

        d.SelectedNode = Node("Phone");
        d.Page!.Questions.Single(q => q.Question == "How does the phone reach the PC?").Options[0].PickCommand.Execute(null);
        await app.Until(() => Node("Proj").Needs == 3 && Node("Phone").Needs == 3, "the tree's counts after the answer");
        Assert.Equal(3, d.Page!.Needs.Count);

        d.SelectedNode = Node("Quiet");
        Assert.False(d.Page!.HasNeeds);
        Assert.Contains("1 of 1 cards made, 0 done", d.Page.Summary);
        Assert.Equal("", d.PlannerText);
        await AvaloniaSettle();
        Assert.False(strip.IsEffectivelyVisible);
        app.Shot("design-no-needs");

        d.Ask = "FAKE_ASK which board should the cards go on?";
        d.AskPlannerCommand.Execute(null);
        await app.Until(() => d.PlannerText == "planner: waiting on you", "the planner waiting on the person");
        Assert.True(d.PlannerWaiting);
        await app.Until(() => Node("Quiet").Needs == 1 && d.Page is { HasNeeds: true }, "the planner's ask in Needs you and the tree");
        var ask = Assert.Single(d.Page!.Needs);
        Assert.Equal("planner", ask.Kind);
        Assert.StartsWith("The planner asks: ", ask.Text);
        ask.OpenCommand.Execute(null);
        Assert.Equal("Quiet", d.Page!.Title);
        await AvaloniaSettle();
        app.Shot("design-planner-waiting");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_long_titled_plan_keeps_its_needs_count_and_progress_inside_the_tree()
    {
        using var app = DargApp.Make();
        var made = app.Card("Seamless machine switching first card", "To Do");
        var design = Folder(Path.Combine(app.Docs, "design"));
        Disk.WriteAllText(Path.Combine(design, "proj.md"), """
            ---
            kind: project
            status: draft
            ---
            # Seamless machine switching between every computer I work on, with nothing to remember

            ## Features
            - [Agents and Fettle chats travel with the work from machine to machine](phone.md): the chats go too.
            """);
        Disk.WriteAllText(Path.Combine(design, "phone.md"), $"""
            ---
            kind: feature
            status: draft
            board: Main
            parent: proj
            ---
            # Agents and Fettle chats travel with the work from machine to machine

            ## Questions

            ### Which machine wins when both changed?
            - **The newer** (recommended): simplest.
            - **Ask**: safest.

            ## Cards

            ### {made.Id}: Seamless machine switching first card
            The first step.

            ### Second card
            **What's wanted:** more. **Where:** here. **Done when:** done.
            """);
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Design" });
        var d = app.Project.Design!;
        await app.Until(() => d.Tree.Count == 1 && d.Tree[0].Children.Count == 1 && d.Tree[0].Needs == 1, "the plan tree");
        d.Tree[0].IsExpanded = true;
        await AvaloniaSettle();
        app.Shot("design-tree-long-titles");

        var tree = app.Window.GetVisualDescendants().OfType<TreeView>().Single(t => t.ItemsSource == d.Tree);
        var shown = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
        foreach (var node in new[] { d.Tree[0], d.Tree[0].Children[0] })
        {
            var row = tree.GetVisualDescendants().OfType<DockPanel>().Single(p => p.DataContext == node && p.Parent is not DockPanel);
            var parts = row.GetVisualDescendants().OfType<TextBlock>().ToList();
            var count = parts.Single(t => t.Text == node.NeedsText);
            var progress = parts.Single(t => t.Text == node.Progress && t.Text != "");
            foreach (var part in new[] { count, progress })
            {
                Assert.True(part.IsEffectivelyVisible, $"{part.Text} on {node.Title} hidden");
                var right = part.TranslatePoint(new Point(part.Bounds.Width, 0), shown)!.Value.X;
                Assert.True(right <= shown.Viewport.Width + 0.5,
                    $"\"{part.Text}\" on \"{node.Title}\" ends at {right:0} px, past the tree's {shown.Viewport.Width:0} px");
            }
            Assert.StartsWith(node.Title + "\n", node.Tip);
        }
        Assert.Equal("", app.Crashes());
    }

    static Task AvaloniaSettle() => DargApp.Settle(150);
}
