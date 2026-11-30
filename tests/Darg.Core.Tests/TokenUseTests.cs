using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>WOR-0249: each agent turn's tokens, told from a result line's running totals, filed in the ledger and grouped
/// for the usage bar's breakdown.</summary>
public sealed class TokenUseTests : IDisposable
{
    static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    readonly string _dir = Path.Combine(Path.GetTempPath(), "darg-tokens-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // two turns of one claude -p stream-json process, as Claude Code 2.1.326 ended them (2026-11-30, trimmed): modelUsage
    // and total_cost_usd count from the process's start, so the second turn's numbers hold the first's
    const string First = """{"type":"result","subtype":"success","is_error":false,"result":"Hi","total_cost_usd":0.0135926,"usage":{"input_tokens":2,"cache_creation_input_tokens":67947,"cache_read_input_tokens":0,"output_tokens":6},"modelUsage":{"claude-haiku-5-5":{"inputTokens":2,"outputTokens":6,"cacheReadInputTokens":0,"cacheCreationInputTokens":67947,"webSearchRequests":0,"costUSD":0.0135926,"contextWindow":1000000}},"session_id":"s"}""";
    const string Second = """{"type":"result","subtype":"success","is_error":false,"result":"Bye","total_cost_usd":0.016124,"usage":{"input_tokens":2,"cache_creation_input_tokens":9728,"cache_read_input_tokens":58260,"output_tokens":6},"modelUsage":{"claude-haiku-5-5":{"inputTokens":4,"outputTokens":12,"cacheReadInputTokens":58260,"cacheCreationInputTokens":77675,"webSearchRequests":0,"costUSD":0.016124,"contextWindow":1000000}},"session_id":"s"}""";

    static TurnFinished Turn(string line) => Assert.IsType<TurnFinished>(Assert.Single(StreamParser.Parse(line)));

    [Fact]
    public void A_result_line_gives_its_running_totals_per_model()
    {
        var t = Assert.Single(Turn(Second).Totals);
        Assert.Equal(new ModelTokens("claude-haiku-5-5", 4, 12, 58260, 77675, 0.016124), t);
    }

    [Theory] // shapes an older or odd CLI might send: none may throw, and nothing is made up
    [InlineData("""{"type":"result","result":"x"}""")]
    [InlineData("""{"type":"result","result":"x","modelUsage":null}""")]
    [InlineData("""{"type":"result","result":"x","modelUsage":[]}""")]
    [InlineData("""{"type":"result","result":"x","modelUsage":{"m":5}}""")]
    public void A_result_line_without_model_usage_gives_none(string line) => Assert.Empty(Turn(line).Totals);

    [Fact]
    public void Odd_numbers_count_as_none()
    {
        var t = Assert.Single(Turn("""{"type":"result","modelUsage":{"m":{"inputTokens":"lots","outputTokens":-5,"costUSD":"x","cacheReadInputTokens":7}}}""").Totals);
        Assert.Equal(new ModelTokens("m", 0, 0, 7, 0, 0), t);
    }

    [Fact]
    public void Each_turn_is_what_it_added_to_the_totals()
    {
        var tally = new TokenTally();
        var one = Assert.Single(tally.Turn(Turn(First).Totals));
        Assert.Equal(67947 + 2 + 6, one.Total);
        var two = Assert.Single(tally.Turn(Turn(Second).Totals));
        Assert.Equal(("claude-haiku-5-5", 2L, 6L, 58260L, 9728L), (two.Model, two.Input, two.Output, two.CacheRead, two.CacheWrite));
        Assert.Equal(0.016124 - 0.0135926, two.Cost, 9);
        Assert.Empty(tally.Turn(Turn(Second).Totals)); // the same totals again: nothing new
    }

    [Fact]
    public void A_resumed_process_carries_on_from_the_totals_the_conversation_ended_on()
    {
        // one conversation on Claude Code 2.1.326 (2026-11-30, trimmed): a process's two turns ended on these totals...
        const string ended = """{"type":"result","is_error":false,"result":"ok","total_cost_usd":0.01627961,"modelUsage":{"claude-haiku-5-5":{"inputTokens":4,"outputTokens":6,"cacheReadInputTokens":59521,"cacheCreationInputTokens":78405,"costUSD":0.01627961}}}""";
        // ...then a new process resumed it with --resume, and its one turn reported them plus its own (its usage, the
        // turn alone: 2 in, 3 out, 68957 cache read, 63 cache write)
        const string resumed = """{"type":"result","is_error":false,"result":"ok","total_cost_usd":0.01698348,"usage":{"input_tokens":2,"cache_creation_input_tokens":63,"cache_read_input_tokens":68957,"output_tokens":3},"modelUsage":{"claude-haiku-5-5":{"inputTokens":6,"outputTokens":9,"cacheReadInputTokens":128478,"cacheCreationInputTokens":78468,"costUSD":0.01698348}}}""";
        var tally = new TokenTally(); // the resumed process's, which starts empty
        tally.CarryOn(Turn(ended).Totals);
        var t = Assert.Single(tally.Turn(Turn(resumed).Totals));
        Assert.Equal(("claude-haiku-5-5", 2L, 3L, 68957L, 63L), (t.Model, t.Input, t.Output, t.CacheRead, t.CacheWrite));
        Assert.Equal(0.01698348 - 0.01627961, t.Cost, 9);
    }

    // the line Claude Code 2.1.326 wrote into a conversation's file as its process exited cleanly after one turn (2026-11-30)
    const string CostStateLine = """{"type":"cost-state","sessionId":"s1","totalCostUSD":0.014123100000000001,"totalAPIDuration":1571,"totalDuration":11580,"startTime":1796043917359,"modelUsage":{"claude-haiku-5-5":{"inputTokens":2,"outputTokens":3,"thinkingTokens":0,"cacheReadInputTokens":0,"cacheCreationInputTokens":70607,"cacheCreationEphemeral5mInputTokens":0,"cacheCreationEphemeral1hInputTokens":70607,"webSearchRequests":0,"costUSD":0.014123100000000001}},"hasUnknownModelCost":false}""";

    static string Result(long input, long output, long read, long write, double cost) => new JsonObject
    {
        ["type"] = "result", ["is_error"] = false, ["result"] = "ok", ["total_cost_usd"] = cost,
        ["modelUsage"] = new JsonObject
        {
            ["claude-haiku-5-5"] = new JsonObject
            {
                ["inputTokens"] = input, ["outputTokens"] = output, ["cacheReadInputTokens"] = read,
                ["cacheCreationInputTokens"] = write, ["costUSD"] = cost,
            },
        },
    }.ToJsonString();

    [Fact]
    public void A_resume_after_processes_that_never_exited_cleanly_carries_on_from_the_last_cost_state_line()
    {
        // QA's conversation (2026-11-30, real CLI): turn 1's process exited cleanly and wrote cost-state; turn 2's was
        // ended by Darg closing, so wrote none; turns 3 and 4 each ran in a process resumed after Darg reopened, and each
        // reported that one cost-state line's totals plus its own turn (their usage: 2 in, 3 out, 70621 / 70660 cache read, 64 written)
        var projects = Path.Combine(_dir, "projects");
        var file = SessionCarry.ConversationFile(projects, _dir, "s1");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, [
            """{"type":"cost-state","sessionId":"s1","modelUsage":{"claude-haiku-5-5":{"inputTokens":1,"outputTokens":1,"cacheReadInputTokens":1,"cacheCreationInputTokens":1,"costUSD":0.001}}}""", // an older one
            CostStateLine,
            """{"type":"user","message":{"content":"cost-state"}}""", // the word in a message isn't the line
            """{"type":"assistant","message":{"usage":{"input_tokens":2}}}""",
            """{"type":"cost-state","sessionId":"s1","modelUsage":{"claude-haiku""", // a line cut off as the file was copied
        ]);
        var turnOne = new ModelTokens("claude-haiku-5-5", 2, 3, 0, 70607, 0.014123100000000001);
        Assert.Equal([turnOne], SessionCarry.CarriedTokens(projects, _dir, "s1"));

        foreach (var (read, cost) in new[] { (70621L, 0.0141464), (70660L, 0.0141468) })
        {
            var tally = new TokenTally(); // each turn in a process of its own
            tally.CarryOn(SessionCarry.CarriedTokens(projects, _dir, "s1"));
            var t = Assert.Single(tally.Turn(Turn(Result(4, 6, read, 70671, 0.014123100000000001 + cost)).Totals));
            Assert.Equal((2L, 3L, read, 64L), (t.Input, t.Output, t.CacheRead, t.CacheWrite));
            Assert.Equal(cost, t.Cost, 9);
        }
    }

    [Fact]
    public void With_no_clean_exit_yet_a_resume_carries_on_from_nothing()
    {
        var projects = Path.Combine(_dir, "projects");
        Assert.Empty(SessionCarry.CarriedTokens(projects, _dir, "none")); // no file at all
        var file = SessionCarry.ConversationFile(projects, _dir, "s2");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, ["""{"type":"user","message":{"content":"hi"}}""", """{"type":"cost-state","modelUsage":"""]); // half written
        Assert.Empty(SessionCarry.CarriedTokens(projects, _dir, "s2"));
        File.WriteAllLines(file, ["""{"type":"user","message":{"content":"hi"}}"""]);
        Assert.Empty(SessionCarry.CarriedTokens(projects, _dir, "s2"));
    }

    [Fact]
    public void Totals_that_fall_are_a_fresh_count_taken_whole()
    {
        var tally = new TokenTally();
        tally.Turn([new("m", 100, 100, 100, 100, 1)]);
        Assert.Equal(new ModelTokens("m", 5, 5, 5, 5, 0.1), Assert.Single(tally.Turn([new("m", 5, 5, 5, 5, 0.1)])));
    }

    [Fact]
    public void A_second_model_in_a_turn_counts_from_its_own_start()
    {
        var tally = new TokenTally();
        tally.Turn([new("opus", 10, 10, 10, 10, 1)]);
        var used = tally.Turn([new("opus", 20, 10, 10, 10, 1.5), new("haiku", 3, 3, 0, 0, 0.01)]);
        Assert.Equal(2, used.Count);
        Assert.Equal(10, used.Single(u => u.Model == "opus").Total);
        Assert.Equal(6, used.Single(u => u.Model == "haiku").Total);
    }

    static TokenEntry Entry(string agent, double cost, long tokens, string project = "proj", string? card = null, string? queue = null,
        string? kind = AgentPurposes.Work, DateTimeOffset? at = null, string model = "opus") => new()
    {
        At = at ?? Now, Project = project, ProjectName = project.Length == 0 ? null : project.ToUpperInvariant(), Agent = agent,
        AgentName = "Agent " + agent, Kind = kind, Card = card, Queue = queue, Models = [new(model, tokens, 0, 0, 0, cost)],
    };

    [Fact]
    public void The_ledger_keeps_turns_in_a_file_and_reads_them_back_from_a_time()
    {
        var ledger = new TokenLedger();
        ledger.Attach(_dir, Now);
        ledger.Add(Entry("a", 1, 100, at: Now - TimeSpan.FromHours(6)));
        ledger.Add(Entry("b", 2, 200, card: "WOR-0001", queue: "Night"));
        ledger.Add(Entry("c", 0, 0) with { Models = [] }); // a turn that used nothing isn't written
        var read = ledger.Since(Now - TimeSpan.FromHours(5));
        var b = Assert.Single(read);
        Assert.Equal(("b", "WOR-0001", "Night", 200L, 2.0), (b.Agent, b.Card, b.Queue, b.Tokens, b.Cost));
        Assert.Equal(2, File.ReadAllLines(TokenLedger.PathFor(_dir)).Length);
        // another ledger on the same instance (the app started again) reads the same file
        var again = new TokenLedger();
        again.Attach(_dir, Now);
        Assert.Equal(2, again.Since(DateTimeOffset.MinValue).Count);
    }

    [Fact]
    public void Turns_older_than_the_week_are_dropped_as_it_is_attached_and_a_broken_line_is_skipped()
    {
        Directory.CreateDirectory(_dir);
        var ledger = new TokenLedger();
        ledger.Attach(_dir, Now - TimeSpan.FromDays(20));
        ledger.Add(Entry("old", 1, 1, at: Now - TimeSpan.FromDays(9)));
        ledger.Add(Entry("new", 1, 1, at: Now - TimeSpan.FromDays(6)));
        ledger.Since(DateTimeOffset.MinValue); // waits for the writes
        File.AppendAllText(TokenLedger.PathFor(_dir), "{\"at\":\"2026-11-30T1"); // a line cut short by a crash
        var fresh = new TokenLedger();
        fresh.Attach(_dir, Now);
        Assert.Equal("new", Assert.Single(fresh.Since(DateTimeOffset.MinValue)).Agent);
        Assert.Single(File.ReadAllLines(TokenLedger.PathFor(_dir)));
    }

    [Fact]
    public void Unattached_it_keeps_turns_in_memory_only()
    {
        var ledger = new TokenLedger();
        ledger.Add(Entry("a", 1, 1));
        Assert.Single(ledger.Since(DateTimeOffset.MinValue));
        Assert.False(Directory.Exists(_dir));
    }

    static readonly List<TokenEntry> Mix =
    [
        Entry("a1", 3.0, 1_000_000, card: "WOR-0001", queue: "Night"),
        Entry("a1", 1.0, 500_000, card: "WOR-0001", queue: "Night"),
        Entry("a2", 2.0, 4_000_000, card: "WOR-0002", kind: AgentPurposes.Qa),
        Entry("b1", 1.5, 100_000, project: "beta", kind: AgentPurposes.Chat),
        Entry("f1", 0.5, 50_000, project: "", kind: "fettle", model: "haiku"),
    ];

    [Fact]
    public void By_project_the_heaviest_comes_first_with_its_share_of_the_cost()
    {
        var rows = TokenBreakdown.Group(Mix, TokenBreakdown.ByProject);
        Assert.Equal(["PROJ", "BETA", "No project (Fettle)"], rows.Select(r => r.Label));
        Assert.Equal(6.0 / 8, rows[0].Share, 6);
        Assert.Equal(3, rows[0].Turns);
        Assert.Equal(5_500_000, rows[0].Tokens);
        Assert.Equal("2 agents", rows[0].Detail);
        Assert.Equal(1, rows.Sum(r => r.Share), 6);
    }

    [Fact]
    public void By_agent_each_names_its_project_kind_and_card()
    {
        var rows = TokenBreakdown.Group(Mix, TokenBreakdown.ByAgent);
        Assert.Equal(["a1", "a2", "b1", "f1"], rows.Select(r => r.Key));
        Assert.Equal("Agent a1", rows[0].Label);
        Assert.Equal("PROJ · card work · WOR-0001", rows[0].Detail);
        Assert.Equal(("proj", AgentPurposes.Work), (rows[0].Project, rows[0].Kind));
        Assert.Equal("fettle", rows[3].Kind);
    }

    [Fact]
    public void By_queue_and_card_what_has_none_comes_last_whatever_its_size()
    {
        var queues = TokenBreakdown.Group(Mix, TokenBreakdown.ByQueue);
        Assert.Equal(["Night", "Not started by a queue"], queues.Select(r => r.Label));
        Assert.Equal(0.5, queues[0].Share, 6);
        var cards = TokenBreakdown.Group(Mix, TokenBreakdown.ByCard);
        Assert.Equal(["WOR-0001", "WOR-0002", ""], cards.Select(r => r.Key));
        Assert.Equal("PROJ · 1 agent", cards[0].Detail);
        Assert.Equal("WOR-0001", cards[0].Label); // its agents aren't named for it
        var named = TokenBreakdown.Group([Entry("q", 1, 1, card: "WOR-0009") with { AgentName = "WOR-0009 Fix the bar" }], TokenBreakdown.ByCard);
        Assert.Equal("WOR-0009 Fix the bar", named[0].Label); // a card agent's name carries the card's title
    }

    [Fact]
    public void By_kind_and_by_model()
    {
        Assert.Equal(["Card work", "QA", "Chat", "Fettle"], TokenBreakdown.Group(Mix, TokenBreakdown.ByKind).Select(r => r.Label));
        var models = TokenBreakdown.Group(Mix, TokenBreakdown.ByModel);
        Assert.Equal(["opus", "haiku"], models.Select(r => r.Label));
        Assert.Equal(7.5 / 8, models[0].Share, 6);
    }

    [Fact]
    public void Without_any_cost_the_shares_go_by_tokens()
    {
        var rows = TokenBreakdown.Group([Entry("a", 0, 300), Entry("b", 0, 100)], TokenBreakdown.ByAgent);
        Assert.Equal([0.75, 0.25], rows.Select(r => r.Share));
    }

    [Theory]
    [InlineData(950, "950")]
    [InlineData(12_345, "12k")]
    [InlineData(1_234, "1.2k")]
    [InlineData(4_100_000, "4.1M")]
    [InlineData(41_000_000, "41M")]
    public void Counts_read_short(long n, string shown) => Assert.Equal(shown, TokenBreakdown.Count(n));

    [Fact]
    public void Periods_start_from_the_windows_resets_when_known()
    {
        var meter = new UsageMeter();
        Assert.Equal(Now - TimeSpan.FromHours(5), TokenBreakdown.Start(TokenBreakdown.Window, Now, meter));
        Assert.Equal(Now - TimeSpan.FromDays(7), TokenBreakdown.Start(TokenBreakdown.Week, Now, meter));
        meter.Report(new UsageLimited("allowed", null, null)
        {
            Windows = [new(UsageWindow.FiveHour, 0.3, Now + TimeSpan.FromHours(2), "allowed"), new(UsageWindow.Week, 0.5, Now + TimeSpan.FromDays(3), "allowed")],
        }, Now);
        Assert.Equal(Now - TimeSpan.FromHours(3), TokenBreakdown.Start(TokenBreakdown.Window, Now, meter));
        Assert.Equal(Now - TimeSpan.FromDays(4), TokenBreakdown.Start(TokenBreakdown.Week, Now, meter));
        Assert.Equal(WorkTimer.DayStart(Now), TokenBreakdown.Start(TokenBreakdown.Today, Now, meter));
    }

    [Fact]
    public void The_api_report_groups_one_way_or_every_way_and_refuses_what_it_doesnt_know()
    {
        var ledger = new TokenLedger();
        foreach (var e in Mix) ledger.Add(e);
        var meter = new UsageMeter();
        var all = TokenBreakdown.Report(new ApiArgs(new JsonObject()), ledger, meter, Now);
        Assert.Equal(5, (int)all["turns"]!);
        Assert.Equal(TokenBreakdown.Groupings.Length, all["groups"]!.AsObject().Count);
        var one = TokenBreakdown.Report(new ApiArgs(new JsonObject { ["by"] = "card", ["top"] = "1" }), ledger, meter, Now);
        var cards = one["groups"]!["card"]!.AsArray();
        Assert.Equal("WOR-0001", (string?)Assert.Single(cards)!["key"]);
        Assert.Equal(2, (int)one["groups"]!["cardMore"]!);
        Assert.Throws<ApiError>(() => TokenBreakdown.Report(new ApiArgs(new JsonObject { ["by"] = "colour" }), ledger, meter, Now));
        Assert.Throws<ApiError>(() => TokenBreakdown.Report(new ApiArgs(new JsonObject { ["period"] = "year" }), ledger, meter, Now));
    }
}
