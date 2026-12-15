using System.Text.Json.Nodes;
using Darg.Core;

namespace Darg.Core.Tests;

/// <summary>MER-0007: renumbering a card on this machine, and everything here that points at it: its file and heading, the
/// boards, notes, reports, mistake log, queues, saved agents, plan rows with its title, its branch, and a decision waiting
/// on the phone.</summary>
public sealed class CardRenumberTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("darg-renumber-").FullName;
    readonly string _repo;
    readonly string _darg;

    public CardRenumberTests()
    {
        _repo = Path.Combine(_dir, "repo");
        Directory.CreateDirectory(_repo);
        _darg = Path.Combine(_repo, ProjectData.FolderName);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Darg tests");
        Git("config", "user.email", "tests@example.com");
        Git("config", "commit.gpgsign", "false");
        Write(Path.Combine(_repo, "README.md"), "# Proj\n");
        Git("add", "README.md");
        Git("commit", "-q", "-m", "code");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    string Git(params string[] args) => TwoMachines.Git(_repo, args);

    static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    string D(string relative) => Path.Combine(_darg, relative.Replace('/', Path.DirectorySeparatorChar));

    RenumberScope Scope => RenumberScope.ForRepo(_repo);

    const string Card = "# WOR-0200: Count the coins\n\n- **Status:** In Progress\n- **Type:** Task\n- **Labels:**\n- **Created:** 2026-12-01\n\n## Description\n\nCount them.\n";

    [Fact]
    public void Everything_that_names_the_card_names_the_new_id_and_the_other_machines_plan_row_stays()
    {
        Write(D("tasks/Main/board.json"), "{ \"prefix\": \"WOR\", \"order\": { \"c1\": [\"WOR-0201\", \"WOR-0200\"] } }\n");
        Write(D("tasks/Main/items/WOR-0200 - Count the coins.md"), Card);
        Write(D("tasks/Main/items/WOR-0201 - Stack the coins.md"),
            "# WOR-0201: Stack the coins\n\n- **Status:** Backlog\n- **Blocked by:** WOR-0200, WOR-0150\n\n## Description\n\n" +
            "After [WOR-0200](card:WOR-0200) is done; WOR-0200 again. Not WOR-02001 or XWOR-0200.\n");
        Write(D("tasks/Other/items/OTH-0001 - Elsewhere.md"), "# OTH-0001: Elsewhere\n\n- **Status:** Backlog\n\n## Description\n\nSee WOR-0200.\n");
        Write(D("notes/a-thought.md"), "---\ncolumn: Ideas\nticket: WOR-0200\n---\n\nCount the coins\n");
        Write(D("reports/20261202-0444-WOR-0200.md"), "---\ncard: WOR-0200\ntitle: Count the coins\n---\n\n## Asked\n\nWOR-0200.\n");
        Write(D("reports/archive/20261201-0900-WOR-0200-qa.md"), "---\nstatus: qa\ncard: WOR-0200\n---\n");
        Write(D("mistakes/mistake_log.md"), "# Mistakes\n\n### 2026-12-01: On WOR-0200\n");
        Write(D("queues.json"), "[ { \"name\": \"Q\", \"cards\": [\"WOR-0200\"] } ]\n");
        Write(D("agents/a1/agent.json"), "{\n  \"id\": \"a1\",\n  \"name\": \"WOR-0200: Count\",\n  \"cwd\": \"{repo:repo}\",\n  \"cardId\": \"WOR-0200\",\n  \"updated\": \"2026-12-01T10:00:00\"\n}");
        Write(D("agents/a2/agent.json"), "{\n  \"id\": \"a2\",\n  \"cardId\": \"WOR-0150\"\n}");
        var plan = Path.Combine(_repo, "docs", "design", "coins.md");
        Write(plan, "# Coins\n\n## Cards\n\n### WOR-0200: Count the coins\nCount them.\n**Blocked by:** none\n\n### WOR-0200: Polish the coins\nThe other machine's.\n");
        Git("branch", "wor-0200"); // never pushed

        var r = CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "WOR-0200", "WOR-0202", new DateTime(2026, 12, 2));

        // the card: new file name and heading, and a line saying what it was
        Assert.False(File.Exists(D("tasks/Main/items/WOR-0200 - Count the coins.md")));
        var card = File.ReadAllText(D("tasks/Main/items/WOR-0202 - Count the coins.md"));
        Assert.StartsWith("# WOR-0202: Count the coins\n", card);
        Assert.Contains("- **Created:** 2026-12-01\n- **Renumbered from:** WOR-0200 (2026-12-02)\n\n## Description", card);
        Assert.Equal(D("tasks/Main/items/WOR-0202 - Count the coins.md"), r.File);
        // the blocker line, the card link and bare ids, on every board; longer ids untouched
        var other = File.ReadAllText(D("tasks/Main/items/WOR-0201 - Stack the coins.md"));
        Assert.Contains("- **Blocked by:** WOR-0202, WOR-0150", other);
        Assert.Contains("After [WOR-0202](card:WOR-0202) is done; WOR-0202 again. Not WOR-02001 or XWOR-0200.", other);
        Assert.Contains("See WOR-0202.", File.ReadAllText(D("tasks/Other/items/OTH-0001 - Elsewhere.md")));
        Assert.Contains("[\"WOR-0201\", \"WOR-0202\"]", File.ReadAllText(D("tasks/Main/board.json")));
        // the note's ticket, the reports (property and file names), the mistake log, the queue
        Assert.Contains("ticket: WOR-0202", File.ReadAllText(D("notes/a-thought.md")));
        Assert.Contains("card: WOR-0202", File.ReadAllText(D("reports/20261202-0444-WOR-0202.md")));
        Assert.False(File.Exists(D("reports/20261202-0444-WOR-0200.md")));
        Assert.Contains("card: WOR-0202", File.ReadAllText(D("reports/archive/20261201-0900-WOR-0202-qa.md")));
        Assert.Contains("On WOR-0202", File.ReadAllText(D("mistakes/mistake_log.md")));
        Assert.Contains("\"WOR-0202\"", File.ReadAllText(D("queues.json")));
        // the saved agent on it (its other fields as written), not the one on another card
        var agent = JsonNode.Parse(File.ReadAllText(D("agents/a1/agent.json")))!;
        Assert.Equal("WOR-0202", (string?)agent["cardId"]);
        Assert.Equal("{repo:repo}", (string?)agent["cwd"]);
        Assert.Equal("2026-12-01T10:00:00", (string?)agent["updated"]);
        Assert.Equal("WOR-0150", (string?)JsonNode.Parse(File.ReadAllText(D("agents/a2/agent.json")))!["cardId"]);
        // the plan row with its title, not the other machine's row with the same id
        var planText = File.ReadAllText(plan);
        Assert.Contains("### WOR-0202: Count the coins\n", planText);
        Assert.Contains("### WOR-0200: Polish the coins\n", planText);
        Assert.Equal([plan], r.Plans);
        // the branch, never pushed, renamed
        Assert.Equal("wor-0202", r.BranchRenamed);
        Assert.Null(r.BranchKept);
        Assert.Equal("", Git("branch", "--list", "wor-0200").Trim());
        Assert.Contains("wor-0202", Git("branch", "--list", "wor-0202"));
        Assert.Contains("tasks/Main/items/WOR-0200 - Count the coins.md", r.Changed);
        Assert.Contains("tasks/Main/items/WOR-0202 - Count the coins.md", r.Changed);
        Assert.Contains("agents/a1/agent.json", r.Changed);
        Assert.Equal("WOR-0200 renumbered to WOR-0202: the other machine has a WOR-0200", r.Text);
        Assert.Equal("WOR-0200", CardRenumber.OldIdOf("WOR-0202"));
    }

    [Fact]
    public void A_branch_already_pushed_is_kept_and_the_card_names_it()
    {
        Write(D("tasks/Main/items/WOR-0200 - Count the coins.md"), Card);
        Git("branch", "wor-0200");
        Git("update-ref", "refs/remotes/origin/wor-0200", "wor-0200"); // a push left this

        var r = CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "WOR-0200", "WOR-0202");

        Assert.Equal("wor-0200", r.BranchKept);
        Assert.Null(r.BranchRenamed);
        Assert.Contains("wor-0200", Git("branch", "--list", "wor-0200"));
        var card = BoardStore.Parse(File.ReadAllText(r.File), r.File)!;
        Assert.Equal("WOR-0202", card.Id);
        Assert.Equal("wor-0200", CardBranch.Of(card)); // its agents carry on there
    }

    [Fact]
    public void A_card_naming_another_branch_leaves_branches_alone()
    {
        Write(D("tasks/Main/items/WOR-0200 - Count the coins.md"), Card.Replace("Count them.", "Branch: feature-coins\n\nCount them."));
        Git("branch", "wor-0200");

        var r = CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "WOR-0200", "WOR-0202");

        Assert.Null(r.BranchRenamed);
        Assert.Null(r.BranchKept);
        Assert.Contains("wor-0200", Git("branch", "--list", "wor-0200"));
    }

    [Fact]
    public void No_such_card_or_a_taken_id_is_refused_and_nothing_changes()
    {
        Write(D("tasks/Main/items/WOR-0200 - Count the coins.md"), Card);
        Write(D("tasks/Main/items/WOR-0202 - Taken.md"), "# WOR-0202: Taken\n");

        Assert.Throws<ArgumentException>(() => CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "WOR-0999", "WOR-0300"));
        Assert.Throws<ArgumentException>(() => CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "WOR-0200", "WOR-0202"));
        Assert.Equal(Card, File.ReadAllText(D("tasks/Main/items/WOR-0200 - Count the coins.md")));
    }

    [Fact]
    public void A_decision_waiting_on_the_phone_answers_the_new_id_under_its_old_notification()
    {
        var store = new PushStore(DiskFileStore.Instance, _dir);
        var pending = store.Add("proj", "WOR-0200", ["Yes", "No"], DateTime.Now);

        Assert.True(store.Renumber("proj", "WOR-0200", "WOR-0202"));

        // a tap made before still lands, on the new id
        var p = Assert.Single(store.Pending);
        Assert.Equal("WOR-0202", p.Card);
        Assert.Equal("proj-wor-0200", p.Notification);
        Assert.Equal("proj-wor-0200", (string?)PushStore.DecisionMessage(new PushConfig { Topic = "t" }, p, "Proj", "t",
            CardDecision.Parse("**Question:** q\n- **Yes** → done\n- **No** → back\n"))["sequence_id"]);
        Assert.Equal("proj-wor-0200", new PushStore(DiskFileStore.Instance, _dir).Pending.Single().Notification); // kept across a restart
        Assert.Equal(new PushAnswer(pending.Key, "proj", "WOR-0202", "No"), store.Take(null, $"darg {pending.Key} 1"));
        Assert.False(store.Renumber("proj", "WOR-0200", "WOR-0202"));
    }

    [Fact]
    public void A_board_read_takes_a_renumbered_card_for_the_one_it_was()
    {
        var columns = new List<Column> { new("c1", "Backlog"), new("c2", "For Human Attention"), new("c3", "QA"), new("c4", "Done") };
        Card At(string id, string status) => new(id, "t", status, "", "", [], id + ".md", "", null, null);
        var watch = new ColumnWatch();
        watch.Read("f", columns, [At("REN-0001", "For Human Attention"), At("REN-0002", "Done")]);
        Write(D("tasks/Main/items/REN-0001 - t.md"), "# REN-0001: t\n");
        Write(D("tasks/Main/items/REN-0002 - u.md"), "# REN-0002: u\n");
        CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "REN-0001", "REN-0011");
        CardRenumber.Apply(Darg.Core.Platform.Adapters.DiskFileStore.Instance, Scope, "REN-0002", "REN-0012");

        var moves = watch.Read("f", columns, [At("REN-0011", "For Human Attention"), At("REN-0012", "Done")]);

        Assert.Empty(moves.Attention); // no decision report or notification for it "arriving"
        Assert.Empty(moves.Done);
    }
}
