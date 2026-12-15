using System.Text.Json.Nodes;
using Avalonia.Threading;
using Darg.Core;

namespace Darg.Desktop.ViewModels;

/// <summary>The API's card reads (WOR-0140): <c>cards</c> lists a project's cards across its boards with the agent on
/// each, <c>card</c> gives one card whole (text, decision, QA notes, reports, agents). Fettle used to answer board
/// questions by grepping card files and joining them against <c>agents</c> by hand.</summary>
public partial class MainViewModel
{
    const string CardsUsage = "a project's cards across all its boards: {project, column?, label?, text?, agent?}. column is a column's name, or qa, attention " +
        "or done (each board's own; done takes in Completed); label a label; text words in the id, title or description; agent none (no live agent on it), " +
        "live, or any (some agent, finished ones included). Each: id, title, board, column, type, labels, file, agent (the live one: id, state, purpose, or null) " +
        "and agents (every agent started on it, live or not), blockedBy (the cards it waits on: id, found, cleared once in QA or done, cycle), blockedReason and blockedUntil when it is marked blocked by something that is no card (WOR-0248), blocked (any blocker still open, or that reason), blocks (the cards waiting on it) and duplicate (another card file on the project's boards has its id, MER-0008). E.g. {project, column: qa, agent: none} or {project, column: done, agent: any}.";

    const string CardUsage = "one card whole: {project, id}. What cards gives, plus its text (the file), decision (the open Decision it waits on, or null), " +
        "qaNotes, the reports filed for it (archived ones too), every agent on it with what it's doing, and when duplicate, sameId: the other cards with its id (title, board, column, file) and newer, whether this one is the newer (the one to renumber).";

    /// <summary>A card link was clicked (WOR-0158; Fettle's reply naming a card it made, an agent's, a doc's): its
    /// panel opens, on the project on screen if that has it, else the first project that does. False when none has.</summary>
    public bool OpenCardLink(string id)
    {
        var order = Projects.Where(p => p == Selected).Concat(Projects.Where(p => p != Selected));
        foreach (var p in order)
        {
            if (p.Config.Boards is null || p.Board is null || !CardIndex.Read(Files, p.Config.Boards).Any(c => c.Card.Id == id)) continue;
            Setup = null; ToolsPage = null; // a page over the tabs would hide it, as the API's show
            Selected = p;
            if (!p.Board.OpenById(id)) return false;
            p.OpenCommand.Execute(nameof(Section.Board));
            return true;
        }
        return false;
    }

    /// <summary>An agent link was clicked (WOR-0287; Fettle's reply naming an agent): the Agents section opens on the
    /// project that has it (the one on screen first) with that agent selected. False when no project has it.</summary>
    public bool OpenAgentLink(string id)
    {
        var order = Projects.Where(p => p == Selected).Concat(Projects.Where(p => p != Selected));
        foreach (var p in order)
        {
            if (p.Agents?.Find(id) is not { } agent) continue;
            Setup = null; ToolsPage = null; // a page over the tabs would hide it, as the API's show
            Selected = p;
            p.OpenCommand.Execute(nameof(Section.Agents));
            p.Agents.Selected = agent;
            return true;
        }
        return false;
    }

    HashSet<string>? _cardPrefixes;
    DateTime _cardPrefixesRead;

    /// <summary>Whether an ID prefix (WOR) is one of the projects' boards', so a bare card ID in a transcript links to its card.
    /// Read from the board.json files at most once every 30 s: markdown asks it on every redraw of a streaming reply.</summary>
    public bool IsCardPrefix(string prefix)
    {
        if (_cardPrefixes is null || DateTime.UtcNow - _cardPrefixesRead > TimeSpan.FromSeconds(30))
        {
            _cardPrefixes = CardLinks.Prefixes(Projects.Select(p => p.Config.Boards), Files);
            _cardPrefixesRead = DateTime.UtcNow;
        }
        return _cardPrefixes.Contains(prefix);
    }

    /// <summary>An agent on a card as the card commands give it, taken on the UI thread so the boards can be read off it.</summary>
    sealed record CardAgent(string Id, string? CardId, string State, string? Purpose, bool Live, string Name, string? Doing, bool Open, string? Flow)
    {
        public JsonObject Short() => new() { ["id"] = Id, ["state"] = State, ["purpose"] = Purpose, ["live"] = Live };
        public JsonObject Brief() => new() { ["id"] = Id, ["state"] = State, ["purpose"] = Purpose };
    }

    /// <summary>What the card commands need from the app, taken on the UI thread: the project, its boards folder and the
    /// agents on its cards. What they read from disk (every board's card files, the card's text, its reports) is read on a
    /// pool thread (WOR-0340: cards, called 54 times in one log, read every board on the UI thread, which held it 86 s
    /// while the disk was busy).</summary>
    sealed record CardsContext(string Id, string Name, string Boards, IReadOnlyList<CardAgent> Agents, IFileStore Files, string InstanceFolder)
    {
        public List<CardAgent> On(string cardId) => Agents.Where(x => string.Equals(x.CardId, cardId, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    CardsContext CardContext(ApiArgs a)
    {
        var p = FindProject(a);
        if (p.Config.Boards is null) throw new ApiError($"{p.Name} has no boards.");
        var agents = (p.Agents?.Agents ?? []).Where(x => !string.IsNullOrEmpty(x.CardId))
            .Select(x => new CardAgent(x.Id, x.CardId, x.StateText, x.Purpose, x.IsLiveOnCard, x.Name, x.Activity, x.Open, x.Flow?.Status)).ToList();
        return new CardsContext(p.Config.Id, p.Name, p.Config.Boards, agents, Files, Services.InstanceFolder);
    }

    /// <summary>A card command: its context on the UI thread, then <paramref name="run"/> on a pool thread.</summary>
    async Task<string> OffUi(ApiArgs a, Func<ApiArgs, CardsContext, string> run)
    {
        var context = await Ui.InvokeAsync(() => CardContext(a));
        return await Task.Run(() => run(a, context));
    }

    static string Cards(ApiArgs a, CardsContext p)
    {
        var agentFilter = a.Get("agent")?.Trim().ToLowerInvariant();
        if (agentFilter is not (null or "" or "none" or "live" or "any"))
            throw new ApiError($"agent is none, live or any, not \"{a.Get("agent")}\".");
        var column = a.Get("column");
        var all = CardIndex.Read(p.Files, p.Boards);
        var index = Blockers.Index(all);
        var same = SameIdFiles(p.Files, all);
        var cards = CardIndex.Filter(all, column, a.Get("label"), a.Get("text")).ToList();
        if (!string.IsNullOrWhiteSpace(column) && cards.Count == 0 && !all.Any(c => CardIndex.InColumn(c, column)))
        {
            var names = all.Select(c => c.Column).Distinct(StringComparer.OrdinalIgnoreCase);
            throw new ApiError($"No column \"{column}\" on {p.Name}'s boards. Columns: {string.Join(", ", names.Concat(CardIndex.Kinds))}.");
        }
        var list = new JsonArray();
        foreach (var c in cards)
        {
            var on = p.On(c.Card.Id);
            var live = on.FirstOrDefault(x => x.Live);
            var keep = agentFilter switch { "none" => live is null, "live" => live is not null, "any" => on.Count > 0, _ => true };
            if (!keep) continue;
            var row = CardJson(c, index, all, same);
            row["agent"] = live?.Brief();
            row["agents"] = new JsonArray(on.Select(x => (JsonNode?)x.Short()).ToArray());
            list.Add(row);
        }
        return Json(list);
    }

    static string OneCard(ApiArgs a, CardsContext p)
    {
        var id = a.Need("id");
        var all = CardIndex.Read(p.Files, p.Boards);
        if (all.FirstOrDefault(x => x.Card.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } c) throw new ApiError($"No card {id} on {p.Name}'s boards.");
        string text;
        try { text = File.ReadAllText(c.File); }
        catch (IOException e) { throw new ApiError($"Couldn't read {c.File}: {e.Message}"); }
        var on = p.On(c.Card.Id);
        var live = on.FirstOrDefault(x => x.Live);
        var same = SameIdFiles(p.Files, all);
        var row = CardJson(c, Blockers.Index(all), all, same);
        if (same.GetValueOrDefault(c.File) is { } dup)
        {
            row["newer"] = dup.IsNewest(c.File);
            row["sameId"] = new JsonArray(dup.Others(c.File).Select(o => (JsonNode?)new JsonObject
            {
                ["title"] = o.Card.Title, ["board"] = o.Board, ["column"] = o.Column, ["file"] = o.File,
            }).ToArray());
        }
        row["status"] = c.Card.Status;
        row["priority"] = c.Card.Priority;
        row["agent"] = live?.Brief();
        row["agents"] = new JsonArray(on.Select(x =>
        {
            var j = x.Short();
            j["name"] = x.Name; j["doing"] = x.Doing; j["open"] = x.Open; j["flow"] = x.Flow;
            return (JsonNode?)j;
        }).ToArray());
        row["decision"] = CardDecision.Read(text) is { Valid: true } d ? new JsonObject
        {
            ["question"] = d.Question, ["askedBy"] = d.AskedBy, ["context"] = d.Context,
            ["options"] = new JsonArray(d.Options.Select(o => (JsonNode?)new JsonObject
            {
                ["label"] = o.Label, ["recommended"] = o.Recommended, ["action"] = o.Action.ToString().ToLowerInvariant(), ["means"] = o.Description,
            }).ToArray()),
        } : null;
        row["qaNotes"] = CardIndex.QaNotesOf(text);
        row["reports"] = new JsonArray(CardIndex.ReportsFor(p.Files, ReportStore.FolderFor(p.Id, p.InstanceFolder), c.Card.Id).Select(r => (JsonNode?)new JsonObject
        {
            ["file"] = r.File, ["title"] = r.Title, ["date"] = r.Date, ["kind"] = r.Kind.ToString().ToLowerInvariant(),
            ["decision"] = r.Decision.Length > 0 ? r.Decision : null, ["agent"] = r.Agent.Length > 0 ? r.Agent : null,
            ["commits"] = new JsonArray(r.Commits.Select(x => (JsonNode?)x).ToArray()), ["read"] = r.Read,
        }).ToArray());
        row["text"] = text;
        return Json(row);
    }

    /// <summary>MER-0008: the project's cards that share an id with another card file, by file.</summary>
    static Dictionary<string, SameId> SameIdFiles(IFileStore files, IReadOnlyList<BoardCard> all) =>
        CardIndex.Duplicates(files, all).SelectMany(d => d.Cards.Select(c => (c.File, d))).ToDictionary(x => x.File, x => x.d, StringComparer.OrdinalIgnoreCase);

    static JsonObject CardJson(BoardCard c, IReadOnlyDictionary<string, BoardCard> index, IReadOnlyList<BoardCard> all, IReadOnlyDictionary<string, SameId> same)
    {
        var row = new JsonObject
        {
            ["id"] = c.Card.Id, ["title"] = c.Card.Title, ["board"] = c.Board, ["column"] = c.Column, ["type"] = c.Card.Kind,
            ["labels"] = new JsonArray(c.Card.Labels.Select(l => (JsonNode?)l).ToArray()), ["file"] = c.File,
            ["duplicate"] = same.ContainsKey(c.File),
        };
        AddBlockers(row, c.Card, index, all);
        return row;
    }

    /// <summary>WOR-0172: a card's blockedBy (each blocker: id, found, cleared, cycle, and its title, board and column when
    /// found), blocked (any still open), and blocks (the cards waiting on it), so the phone can show them too.</summary>
    static void AddBlockers(JsonObject row, Card card, IReadOnlyDictionary<string, BoardCard> index, IEnumerable<BoardCard> all)
    {
        var states = Blockers.Of(card, index);
        // WOR-0248: blocked by something that isn't a card: why, and what ends it
        if (card.Blocked is { } reason)
        {
            row["blockedReason"] = reason;
            row["blockedUntil"] = card.BlockedUntil;
        }
        row["blockedBy"] = new JsonArray(states.Where(b => !b.IsWait).Select(b => (JsonNode?)new JsonObject
        {
            ["id"] = b.Id, ["found"] = b.Found, ["cleared"] = b.Cleared, ["cycle"] = b.Cycle,
            ["title"] = b.Card?.Card.Title, ["board"] = b.Card?.Board, ["column"] = b.Card?.Column,
        }).ToArray());
        row["blocked"] = states.Any(b => b.Found && !b.Cleared);
        row["blocks"] = new JsonArray(Blockers.Blocks(card.Id, all).Select(x => (JsonNode?)new JsonObject
        {
            ["id"] = x.Card.Id, ["title"] = x.Card.Title, ["board"] = x.Board, ["column"] = x.Column,
        }).ToArray());
    }
}
