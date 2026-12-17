using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darg.Core.Agents;

/// <summary>A line of an agent's transcript as saved: what kind it was and what it showed.</summary>
public sealed class ItemRecord
{
    /// <summary>user, text, note, tool</summary>
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Bad { get; set; }
    public string? Name { get; set; }
    public string? Summary { get; set; }
    public string? ImagePath { get; set; }
    public string? Removed { get; set; }
    public string? Added { get; set; }
    public string? Preview { get; set; }
    public string? Result { get; set; }
    /// <summary>A tool step's preview images (files), shown again when the transcript comes back.</summary>
    public List<string>? Images { get; set; }
    /// <summary>A copy of <see cref="ImagePath"/> in the agent's own <c>previews/</c> (AGE-0004), shown where the original
    /// isn't: made when the picture is one another machine won't have (<see cref="AgentPictures.NeedsCopy"/>).</summary>
    public string? ImageCopy { get; set; }
    /// <summary>Copies of <see cref="Images"/>, one per entry in its order, null where none was needed.</summary>
    public List<string?>? ImageCopies { get; set; }
    /// <summary>The machine the step ran on, which holds the originals of its copies (as AGE-0006 marks a record's).</summary>
    public MachineMark? Machine { get; set; }

    internal ItemRecord Copy() => (ItemRecord)MemberwiseClone();

    internal bool HasPictures => ImagePath is not null || Images is not null || ImageCopy is not null || ImageCopies is not null;

    /// <summary>A copy with every picture path put through <paramref name="f"/> (items are shared with an agent's own
    /// snapshot, so never changed in place).</summary>
    internal ItemRecord MapPictures(Func<string, string> f)
    {
        var c = Copy();
        if (c.ImagePath is not null) c.ImagePath = f(c.ImagePath);
        if (c.Images is not null) c.Images = c.Images.Select(f).ToList();
        if (c.ImageCopy is not null) c.ImageCopy = f(c.ImageCopy);
        if (c.ImageCopies is not null) c.ImageCopies = c.ImageCopies.Select(x => x is null ? null : f(x)).ToList();
        return c;
    }
}

/// <summary>What an agent was started for (WOR-0110), so a running one can be recognised: a card in QA shows Run QA
/// unless a QA agent is at work on it, whatever other agents the card has.</summary>
public static class AgentPurposes
{
    public const string Chat = "chat", Work = "work", Qa = "qa", Improve = "improve", Rework = "rework", Flow = "flow",
        /// <summary>A planner (WOR-0176): drafts a plan in docs/design/ and stays beside its Design page.</summary>
        Plan = "plan";
}

/// <summary>An agent as saved between runs of Darg: enough to list it, show what it did, and
/// carry on (Claude Code keeps the conversation itself; --resume with the session id picks it up).</summary>
public sealed class AgentRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string? CardId { get; set; }
    /// <summary>What it was started for (<see cref="AgentPurposes"/>); null: saved before agents had one.</summary>
    public string? Purpose { get; set; }
    /// <summary>For a Bench chat: the project it was started in (it lists only there). Null: from before chats had one.</summary>
    public string? Project { get; set; }
    /// <summary>For a planner (WOR-0176): the plan file it drafted, so the Design page finds its chat again.</summary>
    public string? Plan { get; set; }
    public string? SessionId { get; set; }
    public List<string> Args { get; set; } = [];
    /// <summary>The model, effort and permission mode picked in the chat (null: the person's own settings);
    /// a resumed session starts with them.</summary>
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string? Mode { get; set; }
    /// <summary>The model / effort above was picked by hand, so Optimise tokens leaves it alone (WOR-0159).</summary>
    public bool ModelByHand { get; set; }
    public bool EffortByHand { get; set; }
    /// <summary>Its profile has <c>Hooks: off</c> (WOR-0236): every session it starts or resumes runs none of the person's
    /// Claude Code hooks (<see cref="ModelProfiles.NoHooksArgs"/>, asked each start rather than saved in <see cref="Args"/>).</summary>
    public bool NoHooks { get; set; }
    /// <summary>Its profile has <c>MCP: none</c> (WOR-0467): every session starts with no MCP servers.</summary>
    public bool NoMcp { get; set; }
    /// <summary>Out of usage, and set to carry on at this time (when the limit resets); null: not waiting.</summary>
    public DateTimeOffset? ContinueAt { get; set; }
    /// <summary>Darg resumed it by itself after it was cut off mid-turn (WOR-0221), and that turn hasn't ended yet: cut off
    /// again, it is left saved rather than resumed again, so a crash loop can't keep restarting it.</summary>
    public bool AutoResumed { get; set; }
    /// <summary>Waiting to start under its project's cap (WOR-0245, <see cref="AgentCap"/>): the first message it will be
    /// sent when it starts. Loaded again, it waits again, in its place by <see cref="Created"/>. Null: it has started.</summary>
    public string? Pending { get; set; }
    /// <summary>The machine that last ran it (AGE-0006): only that one carries it on after a usage reset, starts it from the
    /// line or resumes it cut off; another lists it as running there while <see cref="TurnStarted"/> is set. Null: saved
    /// before machines were marked, which counts as this machine's.</summary>
    public MachineMark? Machine { get; set; }
    /// <summary>When the turn running on <see cref="Machine"/> started; null between turns. Saved at once as a turn starts and
    /// ends, so the mark goes out with the next sync.</summary>
    public DateTimeOffset? TurnStarted { get; set; }
    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }
    public List<ItemRecord> Items { get; set; } = [];

    /// <summary>A copy with lists of its own (the items themselves are shared: nothing changes one once made).</summary>
    public AgentRecord Clone()
    {
        var c = (AgentRecord)MemberwiseClone();
        c.Args = [.. Args];
        c.Items = [.. Items];
        return c;
    }
}

/// <summary>Saved agents, a folder each so forgetting one deletes one folder (AGE-0003): a project's agents in
/// <c>.darg/agents/&lt;agent id&gt;/agent.json</c> and its Fettle chats in <c>.darg/chats/&lt;chat id&gt;/chat.json</c>, both
/// under <see cref="ProjectData.Root"/> (so a project with no repo here keeps them in the instance's data); Fettle chats with
/// no project in <c>&lt;instance&gt;/synced/chats/&lt;chat id&gt;/chat.json</c> (before PER-0006, <c>agents/~bench</c>). Before AGE-0003 each was one flat file,
/// <c>&lt;instance&gt;/agents/&lt;project id or ~bench&gt;/&lt;id&gt;.json</c> (<see cref="LegacyFolder"/>), which
/// <see cref="ProjectData.Migrate"/> moves in once. Paths in them are written as tokens and read back as this machine's
/// (<see cref="PathTokens"/>, AGE-0001), with the roots <see cref="PathTokens.ForStore"/> finds for the folder unless the
/// caller gives its own.</summary>
public static class AgentStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public const string AgentFile = "agent.json", ChatFile = "chat.json";
    /// <summary>The folder name of Fettle's chats with no project, in the instance's <c>agents</c> folder.</summary>
    public const string NoProject = "~bench";

    /// <summary>What a store folder holds, so its paths can be tokenised and its file named without parsing the path.</summary>
    public sealed record Place(string Instance, string? ProjectId, bool Chats, string? Home = null);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Place> Places = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A project's saved agents: <c>&lt;project's .darg&gt;/agents</c>.</summary>
    public static string Folder(string projectId, string instanceFolder, string? home)
    {
        var instance = instanceFolder;
        return Known(Path.Combine(ProjectData.Root(projectId, instance), "agents"), new Place(instance, projectId, false, home));
    }

    /// <summary>Fettle's chats of a project (<c>&lt;project's .darg&gt;/chats</c>), or of none
    /// (<c>&lt;instance&gt;/synced/chats</c>, PER-0006: the person's, so they travel with the settings; their paths are
    /// tokens, so a chat saved on one machine reads on another).</summary>
    public static string ChatsFolder(string? projectId, string instanceFolder, string? home)
    {
        var instance = instanceFolder;
        var folder = projectId is null ? SyncedFolder.File("chats", instance) : Path.Combine(ProjectData.Root(projectId, instance), "chats");
        return Known(folder, new Place(instance, projectId, true, home));
    }

    /// <summary>Every folder Fettle's chats can be in: each project's, then the one for chats of no project.</summary>
    public static List<string> ChatFolders(IEnumerable<string> projectIds, string instanceFolder, string? home)
    {
        var instance = instanceFolder;
        return projectIds.Select(id => ChatsFolder(id, instance, home)).Append(ChatsFolder(null, instance, home))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Every Fettle chat in <paramref name="folders"/>, newest first, each once (two projects can share a repo,
    /// and so a .darg).</summary>
    public static List<AgentRecord> ListAll(IEnumerable<string> folders) =>
        folders.SelectMany(f => List(f)).GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.Updated).ToList();

    /// <summary>Where saved agents were before AGE-0003: flat <c>&lt;id&gt;.json</c> files in <c>&lt;instance&gt;/agents/&lt;project id&gt;</c>
    /// (Fettle's chats: <c>~bench</c>). Only <see cref="ProjectData.Migrate"/> reads it.</summary>
    public static string LegacyFolder(string projectId, string instanceFolder) =>
        Path.Combine(instanceFolder, "agents", projectId);

    static string Known(string folder, Place place)
    {
        Places[Key(folder)] = place.Home is null && Places.TryGetValue(Key(folder), out var had) ? place with { Home = had.Home } : place; // a call without it keeps the home already known
        return folder;
    }

    static string Key(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>What <paramref name="folder"/> holds, if it came from <see cref="Folder"/> or <see cref="ChatsFolder"/>.</summary>
    public static Place? PlaceOf(string folder) => Places.TryGetValue(Key(folder), out var p) ? p : null;

    /// <summary>The record's file name in a store folder: chat.json for Fettle's chats, else agent.json.</summary>
    static string FileName(string folder) =>
        PlaceOf(folder) is { } p ? (p.Chats ? ChatFile : AgentFile)
        : Path.GetFileName(Key(folder)) is "chats" or NoProject ? ChatFile : AgentFile;

    /// <summary>Whether a change a watcher saw at <paramref name="path"/> can change what <see cref="List"/> reads from
    /// <paramref name="folder"/> (AGE-0007): a record's file (written, moved in or deleted), or an agent's whole folder
    /// (made, renamed or deleted). Not a half-written save, a preview or a conversation copy beside the record.</summary>
    public static bool IsRecordChange(string folder, string path)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var parent = Path.GetDirectoryName(full);
            if (string.Equals(parent, Key(folder), StringComparison.OrdinalIgnoreCase)) return true; // an agent's folder
            return string.Equals(Path.GetFileName(full), FileName(folder), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetDirectoryName(parent), Key(folder), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException) { return false; }
    }

    /// <summary>The agent's own folder in a store: what forgetting it deletes.</summary>
    public static string AgentFolder(string folder, string id) => Path.Combine(folder, Safe(id));

    /// <summary>The pictures the agent's transcript shows (AGE-0004): <c>&lt;its folder&gt;/previews</c>.</summary>
    public static string PicturesFolder(string folder, string id) => AgentPictures.Folder(AgentFolder(folder, id));

    /// <summary>A saved agent moving to another store (a Fettle chat joining a project): its pictures go with it, its
    /// record's paths to them follow, it is saved there and its old folder goes.</summary>
    /// <param name="now">Delete the old folder on this thread, waiting for it (<see cref="DeleteNow"/>): for a caller that is
    /// never the UI thread or that waits anyway, such as the start-up migration.</param>
    public static void Move(string from, string to, AgentRecord r, bool now = false, IAgentStoreProbe? probe = null)
    {
        var (was, there) = (AgentFolder(from, r.Id), AgentFolder(to, r.Id));
        AgentPictures.Move(was, there);
        AgentPictures.Rebase(r, was, there);
        Save(to, r);
        if (now) DeleteNow(from, r.Id, probe); else Delete(from, r.Id, probe);
    }

    /// <summary>The agent's saved file in a store.</summary>
    public static string PathOf(string folder, string id) => Path.Combine(AgentFolder(folder, id), FileName(folder));

    /// <summary>An id as a folder name: never a path of its own (an id is hex, but a hand-edited file could say anything).</summary>
    static string Safe(string id)
    {
        var s = FileNames.Safe(id).Replace('/', '_').Replace(Path.DirectorySeparatorChar, '_');
        return s is "" or "." or ".." ? "_" : s;
    }

    /// <summary>Save now. An older save of it still waiting in the background is dropped; one being written as this
    /// is called would land after this and undo it, so then this save waits its turn behind it instead (WOR-0232:
    /// waiting for the writer here held the UI thread up to 10 s).</summary>
    public static void Save(string folder, AgentRecord r, PathTokens? tokens = null, IAgentStoreProbe? probe = null)
    {
        var path = PathOf(folder, r.Id);
        tokens ??= PathTokens.ForStore(folder, PlaceOf(folder)?.Home);
        lock (Gate)
        {
            Waiting.Remove(path);
            Deleted.Remove(path);
            if (_inHand == path) { Queue(path, r, tokens, folder, probe); return; }
        }
        Write(path, r, tokens);
    }

    static void Write(string path, AgentRecord r, PathTokens tokens)
    {
        // saved again just after a delete (a forgotten agent written back): the delete still going would take this save too
        Task? going;
        lock (Gate) going = Going.GetValueOrDefault(Path.GetFullPath(path));
        try { going?.Wait(); } catch (AggregateException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(tokens.Tokenise(r), Json));
        // known before the move, so a read just after it never takes Darg's own save for another's; the stamp is of what
        // this wrote, as the move keeps its size and time and a later write elsewhere changes them
        var full = Path.GetFullPath(path);
        if (FileStamp.Of(tmp) is { } stamp) Written[full] = (stamp, r.Clone());
        else Written.TryRemove(full, out _);
        File.Move(tmp, path, overwrite: true); // never a half-written file
    }

    // ---- Darg's own saves (WOR-0320): each agent saves its record several times a turn, and the store's watcher then
    // read every record in the folder again. What Darg itself wrote is known by the file's size and time, as
    // ProjectFile.TakeWritten knows its own writes by their text, so a StoreCache takes the record from here unread.

    /// <summary>The records this process last wrote, by file, with the size and time each file was written with.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (FileStamp Stamp, AgentRecord Record)> Written =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The record Darg itself last wrote to <paramref name="file"/>, if the file still holds that write (a copy);
    /// null when it wrote none there or the file has changed since. Kept while the write is within
    /// <see cref="CardFileCache.Racy"/> of <paramref name="now"/>, since a later save in the same timestamp tick, of the same
    /// size, has the same stamp and replaces it here; let go once settled, when a reader's copy can be trusted instead.</summary>
    internal static AgentRecord? TakeWritten(string file, FileStamp stamp, DateTime now)
    {
        var key = Path.GetFullPath(file);
        if (!Written.TryGetValue(key, out var mine)) return null;
        if (mine.Stamp != stamp) { Written.TryRemove(KeyValuePair.Create(key, mine)); return null; } // changed since: not ours
        if (stamp.Settled(now)) Written.TryRemove(KeyValuePair.Create(key, mine));
        return mine.Record.Clone();
    }

    /// <summary>A saved record's file read with these roots; null if it won't read.</summary>
    public static AgentRecord? Read(string file, PathTokens tokens, IAgentStoreProbe? probe = null)
    {
        probe?.Read(file);
        try { return JsonSerializer.Deserialize<AgentRecord>(File.ReadAllText(file), Json) is { Id.Length: > 0 } r ? tokens.Expand(r) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The saved agents, newest first; a file that won't read is skipped, not fatal. Saves still waiting
    /// to be written (and the one being written) are listed as they will be, without waiting for the writer, which
    /// stays busy as long as agents keep saving (WOR-0232: waiting here froze the window for up to 10 s).</summary>
    /// <param name="cache">Records already read from this folder (WOR-0320): a file whose size and time haven't changed since,
    /// or that Darg itself last wrote, isn't read again. Null: every file is read.</param>
    public static List<AgentRecord> List(string folder, PathTokens? tokens = null, StoreCache? cache = null, IAgentStoreProbe? probe = null)
    {
        // what's in the background first: a save written while the files are read is then in one or the other
        Dictionary<string, AgentRecord> pending = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> deleted = new(StringComparer.OrdinalIgnoreCase);
        lock (Gate)
        {
            foreach (var (path, w) in Waiting) if (In(folder, path)) pending[Path.GetFullPath(path)] = w.Record;
            if (_inHand is { } p && _inHandRecord is { } h && In(folder, p) && !Deleted.Contains(p)) pending.TryAdd(Path.GetFullPath(p), h);
            foreach (var d in Deleted) if (In(folder, d)) deleted.Add(Path.GetFullPath(d));
            foreach (var d in Going.Keys) if (In(folder, d)) deleted.Add(d); // its folder delete hasn't landed yet (WOR-0373)
        }
        var list = pending.Values.Select(Copy).ToList();
        if (!Directory.Exists(folder)) return list.OrderByDescending(r => r.Updated).ToList();
        tokens ??= PathTokens.ForStore(folder, PlaceOf(folder)?.Home);
        var name = FileName(folder);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(folder))
        {
            var full = Path.GetFullPath(Path.Combine(dir, name));
            seen.Add(full);
            if (pending.ContainsKey(full) || deleted.Contains(full) || !File.Exists(full)) continue; // newer in hand, or going
            if ((cache is null ? Read(full, tokens, probe) : cache.Get(full, tokens)) is { } r) list.Add(r);
        }
        cache?.KeepOnly(folder, seen);
        return list.OrderByDescending(r => r.Updated).ToList();
    }

    /// <summary>Remove a saved agent, its whole folder: a save of it waiting is dropped, and one being written now is
    /// deleted once it lands, so it can't bring the agent back. Returns at once: it waits for neither the writer
    /// (WOR-0232) nor the folder delete (WOR-0373: waiting up to <see cref="UiIo.Wait"/> for it held the UI thread about
    /// 300 ms a card start on a busy drive, as starting a card forgets the agents it replaces). Until the delete lands,
    /// <see cref="List"/> leaves the agent out, so a store follower never lists it again; <see cref="Flush"/> waits for it.</summary>
    public static void Delete(string folder, string id, IAgentStoreProbe? probe = null)
    {
        var path = PathOf(folder, id);
        var full = Path.GetFullPath(path);
        lock (Gate)
        {
            Waiting.Remove(path);
            if (_inHand == path) Deleted.Add(path); // the writer deletes it once written
            // outside the gate and off the UI thread (WOR-0279: a folder delete held it 19 s over 4 stalls); the app is
            // never told to save it again, and a save of it still in hand is deleted by the writer. Started under the gate,
            // so a List after this always has it as going. A thread of its own, as UiIo's work has (WOR-0316): a save of the
            // agent waits for it, and on a busy pool queued work can wait seconds before it even starts.
            // the thread takes itself off the books before it ends (WOR-0414): as continuations that ran after the task was
            // complete, Flush could return and a test see the delete still going. The gate is held until it is registered below.
            Task? delete = null;
            delete = Task.Factory.StartNew(() =>
            {
                try { DeleteFolder(path, probe: probe); }
                finally
                {
                    lock (Gate)
                    {
                        Deleting.Remove(delete!);
                        if (Going.TryGetValue(full, out var g) && g == delete) Going.Remove(full);
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Deleting.Add(delete);
            Going[full] = delete;
        }
    }

    /// <summary><see cref="Delete"/> done on the calling thread, returning once the folder is gone (or its tries are spent).
    /// Never from the UI thread. WOR-0372: the start-up migration's chat moves used Delete, whose folder delete then waited
    /// for a pool thread; with the pool starved (a loaded machine, a full test run) none came within FlushDeletes' 10 s, and
    /// <c>~bench</c> was left behind still holding the old chat folders. (Delete has its own thread since WOR-0373.)</summary>
    public static void DeleteNow(string folder, string id, IAgentStoreProbe? probe = null)
    {
        var path = PathOf(folder, id);
        lock (Gate)
        {
            Waiting.Remove(path);
            if (_inHand == path) Deleted.Add(path); // the writer deletes it again once written
        }
        DeleteFolder(path, NowRetries, probe);
    }

    /// <summary><see cref="DeleteNow"/>'s tries: <see cref="DeleteRetries"/> and then a few seconds more (WOR-0405). Its caller
    /// waits anyway and removes the folder around the record's only once this is gone, so a file held past Delete's ~0.75 s
    /// (a virus scan or the indexer on a machine at full CPU) no longer leaves <c>~bench</c> behind.</summary>
    static readonly TimeSpan?[] NowRetries = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), null];

    /// <summary>Deletes started by <see cref="Delete"/> and not yet finished, for <see cref="Flush"/>.</summary>
    static readonly HashSet<Task> Deleting = [];

    /// <summary>Under <see cref="Gate"/>: the record files whose folder <see cref="Delete"/> is deleting now, by full path.
    /// <see cref="List"/> leaves them out; a save of one waits for its delete before writing (<see cref="Write"/>).</summary>
    static readonly Dictionary<string, Task> Going = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For tests: whether a delete of this record's folder is under way.</summary>
    internal static bool IsGoing(string folder, string id)
    {
        lock (Gate) return Going.ContainsKey(Path.GetFullPath(PathOf(folder, id)));
    }

    /// <summary>A card renumbered (MER-0007): every saved agent in the store on card <paramref name="from"/> is on
    /// <paramref name="to"/>, in its file (only that property is touched, so its paths and Updated stay as written) and
    /// in a save still waiting to be written. An agent open in the app follows through its own view model. Returns the
    /// files changed.</summary>
    public static List<string> RenumberCard(string folder, string from, string to)
    {
        var changed = new List<string>();
        lock (Gate)
            foreach (var (_, w) in Waiting)
                if (string.Equals(w.Record.CardId, from, StringComparison.OrdinalIgnoreCase)) w.Record.CardId = to;
        if (!Directory.Exists(folder)) return changed;
        foreach (var dir in Directory.GetDirectories(folder))
        {
            var file = Path.Combine(dir, AgentFile);
            try
            {
                if (!File.Exists(file) || System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)) is not System.Text.Json.Nodes.JsonObject json) continue;
                var key = json.Select(p => p.Key).FirstOrDefault(k => k.Equals("cardId", StringComparison.OrdinalIgnoreCase));
                if (key is null || !string.Equals((string?)json[key], from, StringComparison.OrdinalIgnoreCase)) continue;
                json[key] = to;
                var tmp = file + ".tmp";
                File.WriteAllText(tmp, json.ToJsonString(Json));
                File.Move(tmp, file, overwrite: true);
                changed.Add(file);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        return changed;
    }

    /// <summary>The folder holding a record's file, and all in it.</summary>
    static void DeleteFolder(string file, TimeSpan?[]? retries = null, IAgentStoreProbe? probe = null)
    {
        var dir = Path.GetDirectoryName(file)!;
        probe?.BeforeDelete(file);
        Written.TryRemove(Path.GetFullPath(file), out _);
        DargSync.Deleting(dir);
        // a file just written can be held a moment (a virus scan or the search indexer opening it, worst on a loaded
        // machine), and two deletes of one folder (Delete's and the writer's) can meet: then try again shortly (WOR-0328)
        foreach (var pause in retries ?? DeleteRetries)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (pause is null) break;
                Thread.Sleep(pause.Value);
            }
        }
        try { if (File.Exists(file)) File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // something holds the folder: the record goes at least
    }

    static readonly TimeSpan?[] DeleteRetries = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500), null];

    /// <summary>The file is <c>folder/&lt;id&gt;/&lt;name&gt;</c>.</summary>
    internal static bool In(string folder, string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path))), Key(folder), StringComparison.OrdinalIgnoreCase);

    /// <summary>A record handed out by <see cref="List"/> that is still waiting to be written: a copy, so a caller
    /// changing it (a new title) doesn't change what the writer is writing.</summary>
    static AgentRecord Copy(AgentRecord r) => r.Clone();

    // ---- Saving in the background (WOR-0076). A long transcript takes a few hundred ms to write, and agents save
    // after every turn: on the UI thread that was a freeze each time. The record is made where the agent lives
    // (a snapshot), and written here; only the newest record of each agent waiting is written.

    static readonly object Gate = new();
    /// <summary>Each agent's newest record waiting, with the store folder its path tokens come from: worked out by the
    /// writer, not the caller (WOR-0318: ForStore reads instance.json's stamp and asks whether each repo exists, which held
    /// the UI thread half a second a burst of saves on a busy drive).</summary>
    static readonly Dictionary<string, (AgentRecord Record, PathTokens? Tokens, string Folder, IAgentStoreProbe? Probe)> Waiting = [];
    /// <summary>Deleted while being written: the writer deletes the file again once its write lands.</summary>
    static readonly HashSet<string> Deleted = new(StringComparer.OrdinalIgnoreCase);
    static Task _writer = Task.CompletedTask;
    static bool _writing;
    static string? _inHand;
    static AgentRecord? _inHandRecord;

    /// <summary>Save in the background: returns at once. <see cref="Flush"/> waits for every save to be written.</summary>
    public static void SaveLater(string folder, AgentRecord r, PathTokens? tokens = null, IAgentStoreProbe? probe = null)
    {
        var path = PathOf(folder, r.Id);
        // no disk here: the caller is the UI thread, and the writer works the tokens out (WOR-0318)
        lock (Gate)
        {
            Deleted.Remove(path); // saved again after a delete: this save stands
            Queue(path, r, tokens, folder, probe);
        }
    }

    /// <summary>Under <see cref="Gate"/>: put a record in the queue and make sure the writer is running.</summary>
    static void Queue(string path, AgentRecord r, PathTokens? tokens, string folder, IAgentStoreProbe? probe)
    {
        Waiting[path] = (r, tokens, folder, probe);
        if (_writing) return;
        _writing = true;
        // a thread of its own, as Delete's folder delete has (WOR-0373), not the pool (WOR-0328): with the pool starved (a
        // machine 86 to 97% committed, a full test run beside other suites) a Task.Run writer got no thread within Flush's
        // 10 s, so Flush came back with the save unwritten (and WOR-0409's test waited over 10 s for the writer to begin).
        // It runs once per burst of saves, so a thread each costs little.
        _writer = Task.Factory.StartNew(WriteWaiting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>The writer's loop, kept alive whatever throws in it (WOR-0414): one that ended on an exception left
    /// <c>_writing</c> set, so no writer was ever started again and every later background save was lost.</summary>
    static void WriteWaiting()
    {
        try { WriteAll(); }
        catch (Exception)
        {
            lock (Gate)
            {
                _inHand = null; _inHandRecord = null;
                // what's still waiting gets a writer of its own; with nothing waiting, the next save starts one
                if (Waiting.Count == 0) _writing = false;
                else _writer = Task.Factory.StartNew(WriteWaiting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }
    }

    static PathTokens Tokens(string folder, IAgentStoreProbe? probe)
    {
        probe?.Tokens(folder);
        return PathTokens.ForStore(folder, PlaceOf(folder)?.Home);
    }

    /// <summary>A save written, tried again shortly when the disk refuses (WOR-0430). A save that follows a folder delete meets
    /// a folder Windows still has as delete-pending while a scanner or indexer holds a file in it: CreateDirectory or the move
    /// then fails with access denied, and the save, which the delete must not take, was lost without a word. A failed save
    /// must never take the agent down, so the last failure is still swallowed.</summary>
    static void WriteTrying(string path, AgentRecord r, PathTokens tokens, IAgentStoreProbe? probe)
    {
        foreach (var pause in WriteRetries)
        {
            try { probe?.BeforeAttempt(path); Write(path, r, tokens); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (pause is null) return;
                Thread.Sleep(pause.Value);
            }
            catch (Exception) { return; }
        }
    }

    static readonly TimeSpan?[] WriteRetries = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), null];

    static void WriteAll()
    {
        while (true)
        {
            AgentRecord r;
            PathTokens? tokens;
            string path, folder;
            IAgentStoreProbe? probe;
            lock (Gate)
            {
                if (Waiting.Count == 0) { _writing = false; _inHand = null; _inHandRecord = null; return; }
                (path, (r, tokens, folder, probe)) = Waiting.First();
                Waiting.Remove(path);
                _inHand = path;
                _inHandRecord = r;
            }
            probe?.BeforeWrite(path);
            bool dropped;
            lock (Gate) dropped = Deleted.Contains(path); // deleted meanwhile: nothing to write, only the delete below
            if (!dropped) WriteTrying(path, r, tokens ?? Tokens(folder, probe), probe);
            // a delete asked for while it was written is done outside the gate (WOR-0318): SaveLater takes the gate on the UI
            // thread, and a folder delete on a busy drive held it as long as the delete took. Still in hand meanwhile, so a
            // Delete asked for during it is done once more before it is let go.
            while (true)
            {
                bool deleted;
                lock (Gate)
                {
                    deleted = Deleted.Remove(path);
                    if (!deleted) { _inHand = null; _inHandRecord = null; }
                }
                if (!deleted) break;
                DeleteFolder(path, probe: probe);
            }
        }
    }

    /// <summary>Write every save still waiting, and wait for the one being written, for the agent folders being deleted,
    /// and for the conversations being copied into agents' folders. Only on closing the app (and in tests): while agents keep saving the writer doesn't
    /// finish, so this waits out its whole timeout.</summary>
    public static void Flush(TimeSpan? timeout = null)
    {
        SessionCarry.Flush(timeout); // the conversations copied into agents' folders too (AGE-0005)
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        // a writer that hit an exception hands over to a new one (WOR-0414), so wait for whichever is current
        while (true)
        {
            Task writer;
            lock (Gate) writer = _writer;
            var wait = limit - clock.Elapsed;
            if (wait <= TimeSpan.Zero) break;
            try { if (!writer.Wait(wait)) break; } catch (AggregateException) { }
            lock (Gate) if (ReferenceEquals(writer, _writer)) break;
        }
        // after the writer: a delete it was asked for during a write is its own, done by then
        var left = limit - clock.Elapsed;
        if (left > TimeSpan.Zero) FlushDeletes(left);
    }

    /// <summary>Wait for the agent folders <see cref="Delete"/> left deleting in the background (WOR-0328), up to
    /// <paramref name="timeout"/>; true when none is left. Never on the UI thread: a delete on a busy drive took 19 s.</summary>
    public static bool FlushDeletes(TimeSpan? timeout = null)
    {
        Task[] deletes;
        lock (Gate) deletes = [.. Deleting];
        try { return deletes.Length == 0 || Task.WaitAll(deletes, timeout ?? TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { return true; }
    }
}

/// <summary>A file's size and last write time (UTC): what tells a record file changed without reading it.</summary>
public readonly record struct FileStamp(long Length, DateTime WrittenUtc)
{
    /// <summary>Written more than <see cref="CardFileCache.Racy"/> before <paramref name="nowUtc"/>: no later write can share this stamp.</summary>
    public bool Settled(DateTime nowUtc) => nowUtc - WrittenUtc > CardFileCache.Racy;

    public static FileStamp? Of(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? new FileStamp(f.Length, f.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}

/// <summary>The records a follower of a store folder last read (WOR-0320), with each file's <see cref="FileStamp"/>, so
/// <see cref="AgentStore.List"/> reads again only a file that changed and wasn't Darg's own save. One per follower (the
/// Agents list, Fettle's chats); safe to use from the reading thread.</summary>
public sealed class StoreCache(IAgentStoreProbe? probe = null)
{
    readonly object _gate = new();
    readonly Dictionary<string, (FileStamp Stamp, bool Trusted, AgentRecord Record)> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The record in <paramref name="file"/> (a copy the caller may change): Darg's own last save there if the file
    /// still holds it, else what was read before if the file's stamp hasn't changed and that read came
    /// <see cref="CardFileCache.Racy"/> after its write (a second write in the same timestamp tick, keeping the size, has
    /// the same stamp: so a read of a file written just before is read again next time, as git treats a racily clean
    /// index entry), else read now; null if it won't read.</summary>
    internal AgentRecord? Get(string file, PathTokens tokens)
    {
        if (FileStamp.Of(file) is not { } stamp)
        {
            lock (_gate) _files.Remove(file);
            return null;
        }
        var now = DateTime.UtcNow; // before looking: a write landing after this can't count as settled
        var r = AgentStore.TakeWritten(file, stamp, now);
        if (r is null)
        {
            lock (_gate)
                if (_files.TryGetValue(file, out var c) && c.Stamp == stamp && c.Trusted) return c.Record.Clone();
            r = AgentStore.Read(file, tokens, probe);
        }
        lock (_gate)
        {
            if (r is null) { _files.Remove(file); return null; }
            _files[file] = (stamp, stamp.Settled(now), r);
        }
        return r.Clone();
    }

    /// <summary>Forget the files in <paramref name="folder"/> that weren't there this read.</summary>
    internal void KeepOnly(string folder, HashSet<string> seen)
    {
        lock (_gate)
            foreach (var f in _files.Keys.Where(f => AgentStore.In(folder, f) && !seen.Contains(f)).ToList()) _files.Remove(f);
    }
}

/// <summary>What a test watches or holds in <see cref="AgentStore"/> (WOR-0544: each was a static hook a test swapped). A caller hands one to the
/// calls it wants watched; none means nothing is. Each method does nothing unless a fake overrides it.</summary>
public interface IAgentStoreProbe
{
    /// <summary>Called with each record file actually read and parsed.</summary>
    void Read(string file) { }
    /// <summary>Called on the writer's thread (never a pool thread, WOR-0409) with each file's path just before it's written.</summary>
    void BeforeWrite(string path) { }
    /// <summary>Called with a record's file just before its folder is deleted, on whichever thread deletes it.</summary>
    void BeforeDelete(string file) { }
    /// <summary>Called with the store folder whenever a save's path tokens are worked out (they read the disk).</summary>
    void Tokens(string folder) { }
    /// <summary>Called before each try at a save's write; may throw as the disk does.</summary>
    void BeforeAttempt(string path) { }
}