using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Darg.Core;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

public class DecisionTests
{
    static string Decision(string agent = "") =>
        "## Decision\n\n" +
        "**Question:** Does dictation work for you?\n" +
        (agent.Length > 0 ? $"**Asked by:** agent {agent}, 2026-11-18 00:00\n" : "") + "\n" +
        "- **Still fails** → back: say what the box showed.\n" +
        "- **Works** (recommended) → done: words land in the box.\n" +
        "- **Not tried yet** → stay: leave it here.\n\n" +
        "**Context:** a real microphone can't be tried from an agent.\n";

    static string Body(string decision = "") => "Dictate into the box.\n\n" + decision + "\n## How to check\n\nClick the mic and speak.\n";

    static string FileOf(DargApp app, Card card) => Path.Combine(app.BoardFolder, "items", card.File);

    [AvaloniaFact]
    public async Task The_panel_shows_the_decision_in_place_of_the_description_recommended_first()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision()));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });

        var editor = app.Board.Editor!;
        Assert.True(editor.ShowDecision);
        Assert.False(editor.MissingDecision);
        Assert.False(editor.DescriptionOpen);
        Assert.False(editor.CanQaVerdict);
        Assert.Equal("Does dictation work for you?", editor.DecisionQuestion);
        Assert.Equal(["Works", "Still fails", "Not tried yet"], editor.DecisionChoices.Select(c => c.Label));
        Assert.True(editor.DecisionChoices[0].Recommended);
        Assert.Equal("a real microphone can't be tried from an agent.", editor.DecisionContext);
        app.Shot("decision");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_long_option_label_wraps_before_its_action_text()
    {
        using var app = DargApp.Make();
        var longLabel = "Send it back because the long title still runs under the corner text and needs to wrap well before it reaches the edge";
        var card = app.Card("long", BoardStore.AttentionName, Body(Decision().Replace("**Still fails**", $"**{longLabel}**")));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        app.Shot("long-label");

        var label = app.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == longLabel);
        var action = app.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Text == "→ send back" && t.DataContext is DecisionChoice c && c.Label == longLabel);
        var labelRight = label.TranslatePoint(new Avalonia.Point(label.Bounds.Width, 0), app.Window)!.Value.X;
        var actionLeft = action.TranslatePoint(new Avalonia.Point(0, 0), app.Window)!.Value.X;
        Assert.True(labelRight <= actionLeft, $"label ends at {labelRight}, action text starts at {actionLeft}");
        Assert.True(label.Bounds.Height > action.Bounds.Height * 1.5, "the long label should wrap onto more than one line");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task The_decision_box_shows_a_screenshot_from_the_card()
    {
        using var app = DargApp.Make();
        var png = Path.Combine(app.BoardFolder, "shot.png");
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        var withShot = Body(Decision()) + $"\n![the panel]({png.Replace('\\', '/')})\n";
        var card = app.Card("looks", BoardStore.AttentionName, withShot);
        var plain = app.Card("no shot", BoardStore.AttentionName, Body(Decision()));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        Assert.True(app.Board.Editor!.HasDecisionPictures);
        Assert.Single(app.Board.Editor.DecisionPictures);
        await app.Api("show", new { project = "proj", section = "Board", card = plain.Id });
        Assert.False(app.Board.Editor!.HasDecisionPictures);
        Assert.Equal("", app.Crashes());
    }

    static string Png(DargApp app, string name, int width, int height)
    {
        var path = Path.Combine(app.BoardFolder, name);
        using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(width, height), new Avalonia.Vector(96, 96),
            Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        using (var frame = bitmap.Lock())
        {
            var row = new int[width];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                    row[x] = x < 8 || y < 8 || x >= width - 8 || y >= height - 8 ? unchecked((int)0xFFFFFFFF)
                        : unchecked((int)0xFF000000) | (x * 255 / width << 16) | (y * 255 / height << 8) | 0x60;
                System.Runtime.InteropServices.Marshal.Copy(row, 0, frame.Address + y * frame.RowBytes, width);
            }
        }
        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return path.Replace('\\', '/');
    }

    static void Click(Avalonia.Visual c)
    {
        var top = Avalonia.Controls.TopLevel.GetTopLevel(c)!;
        var at = c.TranslatePoint(new Avalonia.Point(c.Bounds.Width / 2, c.Bounds.Height / 2), top)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(top, at);
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(top, at, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(top, at, Avalonia.Input.MouseButton.Left);
    }

    static void Key(DargApp app, Avalonia.Input.Key key, Avalonia.Input.PhysicalKey physical) =>
        Avalonia.Headless.HeadlessWindowExtensions.KeyPress(app.Window, key, Avalonia.Input.RawInputModifiers.None, physical, null);

    [AvaloniaFact]
    public async Task Clicking_a_decision_picture_shows_it_full_size_until_clicked_or_escaped()
    {
        using var app = DargApp.Make();
        var wide = Png(app, "wide.png", 1600, 900);
        var other = Png(app, "other.png", 300, 200);
        var card = app.Card("looks", BoardStore.AttentionName, Body(Decision()) + $"\n![the panel]({wide})\n\n![the other]({other})\n");
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        var editor = app.Board.Editor!;
        Assert.Equal(2, editor.DecisionPictures.Count);
        Assert.Equal(720, editor.DecisionPictures[0].Picture.PixelSize.Width);

        List<Avalonia.Controls.Button> Thumbs() => app.Window.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
            .Where(b => b.Classes.Contains("enlarge") && b.IsEffectivelyVisible).ToList();
        Avalonia.Controls.Border Lightbox() => app.Window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Single(b => b.Name == "Lightbox" && b.DataContext == editor);
        await app.Until(() => Thumbs().Count == 2, "the decision pictures drawn");
        Assert.False(Lightbox().IsVisible);
        app.Shot("decision-pictures");

        Click(Thumbs()[0]);
        Assert.True(editor.IsEnlarged);
        Assert.True(Lightbox().IsVisible);
        Assert.Equal(1600, editor.Enlarged!.PixelSize.Width);
        Assert.Contains("1 of 2", editor.EnlargedCaption);
        app.Shot("enlarged");

        Key(app, Avalonia.Input.Key.Right, Avalonia.Input.PhysicalKey.ArrowRight);
        Assert.Equal(300, editor.Enlarged!.PixelSize.Width);
        Key(app, Avalonia.Input.Key.Escape, Avalonia.Input.PhysicalKey.Escape);
        Assert.False(editor.IsEnlarged);
        Assert.Same(editor, app.Board.Editor);

        Click(Thumbs()[1]);
        Assert.Equal(300, editor.Enlarged!.PixelSize.Width);
        Click(Lightbox());
        Assert.False(editor.IsEnlarged);
        Assert.False(Lightbox().IsVisible);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_lowercase_decision_heading_is_answered_like_any_other()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision().Replace("## Decision", "## decision")));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });
        Assert.True(app.Board.Editor!.ShowDecision);

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Works" });
        var text = File.ReadAllText(FileOf(app, card));
        Assert.Equal("Done", app.Read(card.Id).Status);
        Assert.Contains("**Answer:** Works", text);
        Assert.Null(CardDecision.Read(text));
    }

    [AvaloniaFact]
    public async Task A_card_with_no_decision_shows_the_fallback()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body());
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });

        var editor = app.Board.Editor!;
        Assert.False(editor.ShowDecision);
        Assert.True(editor.MissingDecision);
        Assert.True(editor.DescriptionOpen);
        Assert.True(editor.CanQaVerdict);
        Assert.Equal("Click the mic and speak.", editor.WhyHere);
        app.Shot("no-decision");
    }

    [AvaloniaFact]
    public async Task Picking_a_done_option_records_the_answer_and_moves_the_card_to_done()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision()));
        await app.Start();
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });

        app.Board.Editor!.DecisionChoices.Single(c => c.Label == "Works").Command.Execute(null);
        await DargApp.Settle();

        Assert.Equal("Done", app.Read(card.Id).Status);
        var text = File.ReadAllText(FileOf(app, card));
        Assert.Null(CardDecision.Read(text));
        Assert.Contains("## Decision answered", text);
        Assert.Contains("**Answer:** Works", text);
        Assert.Empty(app.Agents.Agents);
    }

    [AvaloniaFact]
    public async Task Picking_a_back_option_sends_it_back_with_the_question_and_notes()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision()));
        await app.Start();

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "still fails", notes = "the box said no sound" });

        Assert.Equal("In Progress", app.Read(card.Id).Status);
        var text = File.ReadAllText(FileOf(app, card));
        Assert.Contains("## QA notes", text);
        Assert.Contains("Does dictation work for you? I picked: Still fails. the box said no sound", text);
        var agent = Assert.Single(app.Agents.Agents);
        Assert.Equal(AgentPurposes.Rework, agent.Purpose);
    }

    [AvaloniaFact]
    public async Task A_stay_option_leaves_the_card_and_its_decision_open()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision()));
        await app.Start();

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Not tried yet" });

        Assert.Equal(BoardStore.AttentionName, app.Read(card.Id).Status);
        Assert.NotNull(CardDecision.Read(File.ReadAllText(FileOf(app, card))));
        Assert.Empty(app.Agents.Agents);
    }

    [AvaloniaFact]
    public async Task An_answer_of_my_own_goes_to_a_new_card_agent_when_the_asker_is_gone()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision("0fa5c0cd01")));
        await app.Start();
        var claude = new MemoryClaude(app);
        using var turns = claude.Hold();

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Use Whisper instead" });

        Assert.Equal("In Progress", app.Read(card.Id).Status);
        var agent = Assert.Single(app.Agents.Agents);
        Assert.Equal(card.Id, agent.CardId);
        await app.Until(() => claude.Prompts().Count > 0, "the new agent to be sent its prompt");
        Assert.Contains("My answer: Use Whisper instead", claude.Prompts()[0]);
        Assert.Contains("The question: Does dictation work for you?", claude.Prompts()[0]);
        Assert.Contains("**Answer:** Use Whisper instead", File.ReadAllText(FileOf(app, card)));
    }

    [AvaloniaFact]
    public async Task An_answer_of_my_own_reaches_a_card_agent_when_the_asker_has_left_the_list()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", "In Progress", Body());
        await app.Start();
        var claude = new MemoryClaude(app);
        var asker = await WorkMovingTo(app, claude, card, () =>
        {
            File.WriteAllText(FileOf(app, card), File.ReadAllText(FileOf(app, card)).Replace("## How to check", Decision(app.Agents.ForCard(card.Id)!.Id) + "\n## How to check"));
            Assert.Null(app.Board.MoveToAttention(card.Id));
        });
        await app.Until(() => !app.Agents.Agents.Contains(asker), "the asker to leave the list once its turn ended");
        using var freshTurn = claude.Hold();

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Use Whisper instead", notes = "the small model" });

        await app.Until(() => claude.Prompts().Any(p => p.Contains("I have answered it")), "the answer to reach a fresh card agent");
        var fresh = Assert.Single(app.Agents.Agents);
        Assert.NotEqual(asker.Id, fresh.Id);
        Assert.Equal(card.Id, fresh.CardId);
        Assert.DoesNotContain(claude.Prompts(), p => p.Contains("decision: you asked"));
        var said = claude.Prompts().Single(p => p.Contains("I have answered it"));
        Assert.Contains("My answer: Use Whisper instead", said);
        Assert.Contains("My notes: the small model", said);
        Assert.Equal("In Progress", app.Read(card.Id).Status);
    }

    static async Task<AgentViewModel> WorkMovingTo(DargApp app, MemoryClaude claude, Card card, Action move)
    {
        using var turns = claude.Hold();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.ForCard(card.Id)!;
        await app.Until(() => agent.State == AgentState.Working, "the card agent to start working");
        move();
        await DargApp.Settle(1000);
        turns.Release();
        await app.Until(() => agent.State is not (AgentState.Starting or AgentState.Working), "the card agent's turn to end");
        return agent;
    }

    static async Task<(Card Card, AgentViewModel Agent)> AgentAsks(DargApp app)
    {
        var card = app.Card("voice mode", "In Progress", Body());
        await app.Start();
        new MemoryClaude(app).Hold();
        await app.Api("work-on", new { project = "proj", card = card.Id });
        var agent = app.Agents.ForCard(card.Id)!;
        await app.Until(() => agent.State == AgentState.Working, "the card agent to start working");
        File.WriteAllText(FileOf(app, card), File.ReadAllText(FileOf(app, card)).Replace("## How to check", Decision(agent.Id) + "\n## How to check"));
        Assert.Null(app.Board.MoveToAttention(card.Id));
        return (card, agent);
    }

    [AvaloniaFact]
    public async Task The_cards_decision_shows_on_its_agent_and_picking_there_answers_the_card()
    {
        using var app = DargApp.Make();
        var (card, agent) = await AgentAsks(app);
        await app.Until(() => agent.OpenDecisions.Any(), "the card's decision to show on its agent");
        var item = agent.OpenDecisions.Single();
        Assert.Equal(card.Id, item.CardId);
        Assert.Equal("Does dictation work for you?", item.Question);
        Assert.Equal(["Works (recommended)", "Still fails", "Not tried yet"], item.Options.Select(o => o.Label));
        app.Agents.Selected = agent;
        await app.Api("show", new { project = "proj", section = "Agents" });
        await DargApp.Settle(200);
        app.Shot("decision-on-agent");

        item.Options[0].Command.Execute(null);
        Assert.False(item.Open);
        Assert.Equal("You picked: Works", item.Outcome);
        Assert.Equal("Done", app.Read(card.Id).Status);
        var text = File.ReadAllText(FileOf(app, card));
        Assert.Contains("**Answer:** Works", text);
        Assert.Null(CardDecision.Read(text));
        await DargApp.Settle(300);
        Assert.Empty(agent.OpenDecisions);
        agent.Save();
        AgentStore.Flush();
        var saved = AgentStore.List(agent.StoreFolder!).Single(r => r.Id == agent.Id);
        Assert.Contains(saved.Items, i => i.Kind == "note" && i.Text == $"{card.Id} asked: Does dictation work for you? → You picked: Works");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Answering_the_cards_decision_closes_it_on_the_agent()
    {
        using var app = DargApp.Make();
        var (card, agent) = await AgentAsks(app);
        await app.Until(() => agent.OpenDecisions.Any(), "the card's decision to show on its agent");
        var item = agent.OpenDecisions.Single();

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Works" });

        Assert.False(item.Open);
        Assert.Contains("approved", item.Outcome);
        Assert.Equal("Done", app.Read(card.Id).Status);
    }

    [AvaloniaFact]
    public async Task A_stay_picked_on_the_agent_leaves_the_decision_open_on_both()
    {
        using var app = DargApp.Make();
        var (card, agent) = await AgentAsks(app);
        await app.Until(() => agent.OpenDecisions.Any(), "the card's decision to show on its agent");
        var item = agent.OpenDecisions.Single();

        item.Pick("Not tried yet");
        Assert.True(item.Open);
        Assert.Contains("stays", item.Note);
        Assert.NotNull(CardDecision.Read(File.ReadAllText(FileOf(app, card))));
        Assert.Equal(BoardStore.AttentionName, app.Read(card.Id).Status);
    }

    [AvaloniaFact]
    public async Task A_card_moved_out_of_attention_closes_its_decision_on_the_agent()
    {
        using var app = DargApp.Make();
        var (card, agent) = await AgentAsks(app);
        await app.Until(() => agent.OpenDecisions.Any(), "the card's decision to show on its agent");
        var item = agent.OpenDecisions.Single();

        await app.Api("move-card", new { project = "proj", card = card.Id, column = "In Progress" });

        await app.Until(() => !item.Open, "the agent's decision to close once the card left the attention column");
        Assert.Contains("no open decision", item.Outcome);
    }

    static async Task<(Card Card, AgentViewModel Asker, MemoryClaude Claude)> QaAsksInChatToo(DargApp app)
    {
        var card = app.Card("FAKE_ASK voice mode", "QA Ready", Body());
        await app.Start();
        var claude = new MemoryClaude(app);
        await app.Api("qa-all", new { project = "proj" });
        var asker = app.Agents.Agents.Single(a => a.CardId == card.Id);
        Assert.Equal(AgentPurposes.Qa, asker.Purpose);
        await app.Until(() => asker.State == AgentState.NeedsYou, "the QA agent to ask in its chat");
        File.WriteAllText(FileOf(app, card), File.ReadAllText(FileOf(app, card)).Replace("## How to check", Decision(asker.Id) + "\n## How to check"));
        Assert.Null(app.Board.MoveToAttention(card.Id));
        await app.Until(() => asker.OpenDecisions.Any(), "the card's decision to show on the asker");
        return (card, asker, claude);
    }

    static bool AskPending(AgentViewModel agent) => agent.Items.OfType<QuestionItem>().Any(q => q.Pending);

    [AvaloniaFact]
    public async Task A_card_with_a_decision_shows_it_and_not_its_askers_question_too()
    {
        using var app = DargApp.Make();
        var (card, asker, claude) = await QaAsksInChatToo(app);
        await app.Api("show", new { project = "proj", section = "Board", card = card.Id });

        var editor = app.Board.Editor!;
        Assert.True(editor.ShowDecision);
        Assert.NotEmpty(editor.AgentAsks);
        Assert.False(editor.ShowAgentAsks);
    }

    [AvaloniaFact]
    public async Task Send_back_on_the_card_settles_the_askers_own_question_and_starts_a_rework_agent()
    {
        using var app = DargApp.Make();
        var (card, asker, claude) = await QaAsksInChatToo(app);

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Still fails", notes = "the box said no sound" });

        Assert.Equal("In Progress", app.Read(card.Id).Status);
        Assert.Contains("Does dictation work for you? I picked: Still fails. the box said no sound", File.ReadAllText(FileOf(app, card)));
        Assert.False(AskPending(asker), "the asker still waits on the same question in its chat");
        Assert.NotEqual(AgentState.NeedsYou, asker.State);
        Assert.DoesNotContain(asker.OpenDecisions, d => d.CardId == card.Id);
        await app.Until(() => claude.Answers().Count > 0, "the asker to be answered");
        var told = claude.Answers()[0];
        Assert.Contains("deny", told);
        Assert.Contains("started an agent to rework it", told);
        var needs = System.Text.Json.Nodes.JsonNode.Parse(await app.Api("needs-you", new { project = "proj" }))!.AsArray();
        Assert.DoesNotContain(needs, n => (string?)n!["agent"] == asker.Id);
        Assert.DoesNotContain(needs, n => (string?)n!["kind"] == "decision");
        var rework = Assert.Single(app.Agents.Agents, a => a.Purpose == AgentPurposes.Rework);
        Assert.Equal(card.Id, rework.CardId);
        await app.Until(() => claude.Prompts().Any(p => p.Contains("the box said no sound")), "the rework agent to be sent the notes");
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task A_send_back_pick_waits_out_a_card_file_held_for_a_moment()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", BoardStore.AttentionName, Body(Decision()));
        await app.Start();

        var held = new FileStream(FileOf(app, card), FileMode.Open, FileAccess.Read, FileShare.Read);
        var let = Task.Run(async () => { await Task.Delay(700); held.Dispose(); });
        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Still fails", notes = "the box said no sound" });
        await let;

        Assert.Equal("In Progress", app.Read(card.Id).Status);
        var text = File.ReadAllText(FileOf(app, card));
        Assert.Contains("**Answer:** Still fails", text);
        Assert.Contains("Does dictation work for you? I picked: Still fails. the box said no sound", text);
        var rework = Assert.Single(app.Agents.Agents, a => a.Purpose == AgentPurposes.Rework);
        Assert.Equal(card.Id, rework.CardId);
        Assert.Equal("", app.Crashes());
    }

    [AvaloniaFact]
    public async Task Approving_on_the_card_settles_the_askers_own_question()
    {
        using var app = DargApp.Make();
        var (card, asker, claude) = await QaAsksInChatToo(app);

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Works" });

        Assert.Equal("Done", app.Read(card.Id).Status);
        Assert.False(AskPending(asker), "the asker still waits on the same question in its chat");
        await app.Until(() => claude.Answers().Count > 0, "the asker to be answered");
        Assert.Contains("done", claude.Answers()[0]);
        Assert.DoesNotContain(app.Agents.Agents, a => a.Purpose == AgentPurposes.Rework);
    }

    [AvaloniaFact]
    public async Task A_stay_on_the_card_leaves_the_askers_own_question_waiting()
    {
        using var app = DargApp.Make();
        var (card, asker, claude) = await QaAsksInChatToo(app);

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Not tried yet" });

        Assert.Equal(BoardStore.AttentionName, app.Read(card.Id).Status);
        Assert.True(AskPending(asker));
        Assert.Equal(AgentState.NeedsYou, asker.State);
    }

    [AvaloniaFact]
    public async Task A_card_landing_with_a_decision_notifies_and_asks_nobody()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", "QA Ready", Body(Decision()));
        await app.Start();

        Assert.Null(app.Board.MoveToAttention(card.Id));
        await app.Until(() => { lock (Sandbox.Notifications) return Sandbox.Notifications.Any(n => n.AgentId == MainViewModel.CardPrefix + card.Id); }, "a notification for the card's decision");
        Notifier.Notification note;
        lock (Sandbox.Notifications) note = Sandbox.Notifications.Single(n => n.AgentId == MainViewModel.CardPrefix + card.Id);
        Assert.Equal("Does dictation work for you?", note.Detail);
        Assert.Contains("needs your decision", note.Title);
        Assert.True(note.NeedsYou, "the toast for a card's decision isn't marked as waiting on you");
        Assert.Contains(app.Main.Notifications, n => n.AgentId == MainViewModel.CardPrefix + card.Id && n.IsAsk);

        await app.Api("decide", new { project = "proj", card = card.Id, answer = "Works" });
        await DargApp.Settle(100);
        Assert.DoesNotContain(app.Main.Notifications, n => n.AgentId == MainViewModel.CardPrefix + card.Id);
    }

    [AvaloniaFact]
    public async Task A_card_landing_without_a_decision_gets_its_agent_asked_for_one()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", "In Progress", Body());
        await app.Start();
        var claude = new MemoryClaude(app);
        var agent = await WorkMovingTo(app, claude, card, () => Assert.Null(app.Board.MoveToAttention(card.Id)));

        await app.Until(() => claude.Prompts().Any(p => p.Contains("has no ## Decision section")), "the agent to be asked for a decision");
        var nudge = claude.Prompts().Single(p => p.Contains("has no ## Decision section"));
        Assert.Contains(card.Id, nudge);
        Assert.Contains("**Question:**", nudge);
        Assert.DoesNotContain(app.Agents.Agents, a => a != agent);
        await app.Until(() => !app.Agents.Agents.Contains(agent), "the agent to go once the turn it was asked in ended");
    }

    [AvaloniaFact]
    public async Task To_attention_writes_the_decision_and_moves_the_card()
    {
        using var app = DargApp.Make();
        var card = app.Card("voice mode", "QA Ready", Body());
        await app.Start();

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Api("to-attention", new { project = "proj", card = card.Id, question = "Ship it?", options = new[] { "Yes → done" } }));
        await app.Api("to-attention", new { project = "proj", card = card.Id, question = "Ship it?", options = new[] { "Yes (recommended) → done: it works", "No → back" }, context = "tests pass" });

        Assert.Equal(BoardStore.AttentionName, app.Read(card.Id).Status);
        var d = CardDecision.Read(File.ReadAllText(FileOf(app, card)))!;
        Assert.True(d.Valid);
        Assert.Equal("Ship it?", d.Question);
        Assert.True(d.Options[0].Recommended);
        Assert.Equal("tests pass", d.Context);
    }
}
