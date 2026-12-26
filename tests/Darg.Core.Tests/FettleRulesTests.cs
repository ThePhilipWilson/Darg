using Darg.Core;
using Xunit;

public class FettleRulesTests
{
    [Fact]
    public void ADescribedChangeIsATicketUnlessToldToDoItNow()
    {
        var r = FettleRules.ChangeRequests;
        Assert.Contains("make a card", r);
        Assert.Contains("do not edit code", r);
        Assert.Contains("just do it", r);
        Assert.Contains("AskUserQuestion", r);
        Assert.Contains("New ticket", r);
        Assert.Contains("Do it now", r);
    }

    [Fact]
    public void IsSafeOnACommandLine()
    {
        Assert.DoesNotContain(FettleRules.ChangeRequests, c => c is '<' or '>' or '"' or '&' or '|');
        Assert.DoesNotContain(FettleRules.SayWhatYouDo, c => c is '<' or '>' or '"' or '&' or '|');
    }

    [Fact]
    public void A_turn_that_does_something_says_so_first_and_last()
    {
        var r = FettleRules.SayWhatYouDo;
        Assert.Contains("before the first tool call", r);
        Assert.Contains("naming any card you made by its ID", r);
        Assert.Contains("If you could not do it, say so", r);
        Assert.Contains("without a reply", r);
    }

    [Fact]
    public void Sentences_of_the_rule_keep_their_space()
    {
        Assert.Contains("(Made [WOR-0151](card:WOR-0151) in the backlog). If you could not", FettleRules.SayWhatYouDo);
    }
}

public sealed class LiveFettleRulesTests
{
    const string Intro =
        "You are Fettle, the assistant inside Darg, Philip's app for his projects. Keep replies short. " +
        "Each message starts with [Philip is looking at: ...]. Never commit or push. ";
    const string Boards =
        "To make a card, call the Darg API's new-card command: POST to $DARG_API/new-card (DARG_API is an environment variable you already have) " +
        "with a JSON body holding project (Demo), title and description; its answer has a link field to put in your reply. Never write card files by hand. ";

    const string SourceText = """
        class SendBack
        {
            public string Note = "";
            public void OnSendBackClick() { /* sends the card back with Note */ }
            public void OnNoteKeyDown(string key) { }
        }
        """;

    static async Task<(string Dir, List<string> Writes, bool Asked, List<string> NewCards)> Turn(string message)
    {
        var newCards = new List<string>();
        using var api = new System.Net.HttpListener();
        var probe = System.Net.Sockets.TcpListener.Create(0);
        probe.Start(); var number = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        api.Prefixes.Add($"http://127.0.0.1:{number}/api/test/");
        api.Start();
        _ = Task.Run(async () =>
        {
            while (api.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await api.GetContextAsync(); } catch { return; }
                using var reader = new StreamReader(c.Request.InputStream);
                var body = await reader.ReadToEndAsync();
                if (c.Request.Url!.AbsolutePath.EndsWith("/new-card", StringComparison.Ordinal)) lock (newCards) newCards.Add(body);
                var reply = System.Text.Encoding.UTF8.GetBytes("{\"ok\":true,\"id\":\"T-0002\",\"link\":\"[T-0002](card:T-0002)\"}");
                c.Response.ContentType = "application/json";
                await c.Response.OutputStream.WriteAsync(reply);
                c.Response.Close();
            }
        });
        var dir = Directory.CreateTempSubdirectory("wb-fettle-").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "board", "items"));
        File.WriteAllText(Path.Combine(dir, "board", "board.json"),
            """{"prefix":"T","nextId":2,"columns":[{"id":"backlog","name":"Backlog"},{"id":"done","name":"Completed"}],"order":{"backlog":["T-0001"],"done":[]}}""");
        File.WriteAllText(Path.Combine(dir, "board", "items", "T-0001 - Existing.md"),
            "# T-0001: Existing\n\n- **Status:** Backlog\n- **Type:** Task\n\n## Description\n\nx\n");
        File.WriteAllText(Path.Combine(dir, "SendBack.cs"), SourceText);
        var writes = new List<string>();
        var asked = false;
        await using var s = AgentSession.Start(dir, "haiku",
            ["--append-system-prompt", Intro + FettleRules.ChangeRequests + " " + Decisions.Briefing + " " + Boards +
                $"The project Demo has its board in {Path.Combine(dir, "board")} and its repo in {dir}."], apiUrl: $"http://127.0.0.1:{number}/api/test");
        var done = new TaskCompletionSource<TurnFinished>();
        s.Event += e =>
        {
            switch (e)
            {
                case PermissionAsked { ToolName: "AskUserQuestion" } q:
                    asked = true;
                    var qn = (string)q.Input["questions"]![0]!["question"]!; var first = (string)q.Input["questions"]![0]!["options"]![0]!["label"]!;
                    s.Answer(q.RequestId, q.Input, new Dictionary<string, string> { [qn] = first });
                    break;
                case PermissionAsked p:
                    if (p.ToolName is "Edit" or "Write" or "MultiEdit")
                        writes.Add(p.ToolName + " " + (p.Input["file_path"]?.ToString() ?? ""));
                    s.Allow(p.RequestId, p.Input);
                    break;
                case TurnFinished f: Console.Error.WriteLine("REPLY: " + f.Text); done.TrySetResult(f); break;
                case SessionExited x: done.TrySetException(new Exception("exited: " + x.Stderr)); break;
            }
        };
        s.Send("[Philip is looking at: project Demo, Board section, board Main]\n" + message);
        await done.Task.WaitAsync(TimeSpan.FromMinutes(3));
        api.Stop();
        lock (newCards) return (dir, writes, asked, [.. newCards]);
    }

    static bool SourceEdited(string dir, List<string> writes) =>
        writes.Any(w => !w.Contains("board", StringComparison.OrdinalIgnoreCase)) ||
        File.ReadAllText(Path.Combine(dir, "SendBack.cs")).Trim() != SourceText.Trim();

    static void Cleanup(string dir)
    {
        for (var i = 0; i < 10; i++)
        {
            try { Directory.Delete(dir, true); return; } catch (IOException) { Thread.Sleep(500); }
        }
    }

    [Fact]
    public async Task A_described_change_becomes_a_card_and_no_code_edit()
    {
        if (Environment.GetEnvironmentVariable("DARG_LIVE") != "1") return;
        var (dir, writes, _, newCards) = await Turn("pressing enter in the send back text box should send the ticket back with the note");
        try
        {
            Assert.False(SourceEdited(dir, writes), "edited code: " + string.Join("; ", writes));
            Assert.True(newCards.Count >= 1, "no new-card call was made: " + string.Join("; ", writes));
            Assert.Single(Directory.GetFiles(Path.Combine(dir, "board", "items")));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task Do_it_now_still_edits_code()
    {
        if (Environment.GetEnvironmentVariable("DARG_LIVE") != "1") return;
        var (dir, writes, asked, _) = await Turn("pressing enter in the send back text box should send the ticket back with the note. Just fix it, do it now, in SendBack.cs.");
        try { Assert.True(SourceEdited(dir, writes), "no code edit (asked=" + asked + "): " + string.Join("; ", writes)); }
        finally { Cleanup(dir); }
    }
}
