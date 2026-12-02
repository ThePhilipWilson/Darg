namespace Darg.Core;

/// <summary>What pressing Sync now would do for a project (DAR-0006): <see cref="Ready"/> runs a round; otherwise
/// <see cref="Text"/> is either the first sync's confirm (<see cref="FirstSync"/>) or why it can't run at all.</summary>
public sealed record SyncNowPlan(string? Repo, bool Ready, bool FirstSync, string Text)
{
    public bool CanRun => Ready || FirstSync;
}

/// <summary>The Sync now button and the API's <c>sync-now</c> (DAR-0006; plan docs/design/darg-on-its-own-branch.md,
/// "Sync now"): a project whose <c>.darg</c> is on its branch gets a round (<see cref="DargSync.Round"/>); one that isn't
/// first gets a confirm saying what its first sync makes, moves and pushes (<see cref="Plan"/>), and on yes
/// <see cref="First"/> attaches it with its vault boards and notes (<see cref="DargBranch.AttachProject"/>) and runs a
/// round. Every call here reads or runs git and gh, so call it off the UI thread; the app lets go of the project's
/// <c>.darg</c> watchers before <see cref="First"/>, since a watcher inside the folder stops its rename.</summary>
public static class SyncNow
{
    /// <summary>What a press would do. Changes nothing (the remote is <see cref="DargRemote.Preview"/>'s).</summary>
    public static SyncNowPlan Plan(string instanceFolder, ProjectConfig p)
    {
        if (ProjectData.RepoOf(p.Id, instanceFolder) is not { } repo)
            return new(null, false, false, $"{p.Name} has no git repo on this machine, so its .darg has no branch to sync.");
        if (DargBranch.IsAttached(repo)) return new(repo, true, false, "");
        if (DargBranch.TrackedBy(repo) is { } tracked) return new(repo, false, false, tracked);
        return new(repo, false, true, Confirm(instanceFolder, p, repo));
    }

    /// <summary>The first sync's confirm, as the plan's Question about it settles: what it makes, moves and pushes.</summary>
    static string Confirm(string instanceFolder, ProjectConfig p, string repo)
    {
        var folder = Path.Combine(repo, ProjectData.FolderName);
        var files = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() : 0;
        var lines = new List<string>
        {
            $"First sync for {p.Name}: it puts .darg ({Count(files, "file")}) on a branch of its own, {DargBranch.Branch}, in {Path.GetFileName(repo)}.",
        };
        foreach (var (what, from) in DargBranch.VaultPlan(instanceFolder, p.Id))
            lines.Add($"It moves the {what} from {from} into it, keeping the old folder as {Path.GetFileName(from)}{DargBranch.MovedMark}.");
        var target = DargRemote.Preview(repo, p.GitHub);
        if (target.Remote is null) lines.Add($"It pushes nothing: {target.Note}");
        else
        {
            if (target.Note.Length > 0) lines.Add(target.Note);
            lines.Add($"Then it pushes the branch to {target.Remote}.");
        }
        lines.Add($"{p.Name} closes and opens again for the move.");
        return string.Join(" ", lines);
    }

    /// <summary>A round for a project already on its branch, as the status line says it.</summary>
    public static string Round(ProjectConfig p, string repo, MachineMark? machine) =>
        Line(p.Name, DargSync.Round(repo, p.GitHub, machine: machine));

    /// <summary>The first sync, once confirmed: where the branch goes (<see cref="DargRemote.For"/>, which may make the
    /// private <c>-darg</c> repo), the attach with the vault's boards and notes, then a round. The line says each.</summary>
    public static (DargAttach Attach, string Line) First(string instanceFolder, ProjectConfig p, string repo, MachineMark? machine)
    {
        var target = DargRemote.For(repo, p.GitHub);
        var attach = DargBranch.AttachProject(instanceFolder, p.Id, target.Remote, machine);
        if (!attach.Ok) return (attach, $"{p.Name}'s first sync stopped: {attach.Message}");
        var round = DargSync.Round(repo, p.GitHub, machine: machine);
        return (attach, $"{attach.Message} {Line(p.Name, round)}");
    }

    /// <summary>A round's result in one line: when, the project, its state in the footer's words, what came and went, and
    /// why nothing was pushed when it wasn't.</summary>
    public static string Line(string project, DargSyncResult r)
    {
        var parts = new List<string> { r.State.Text };
        if (r.Pulled.Count > 0) parts.Add($"{Count(r.Pulled.Count, "file")} pulled");
        if (r.Pushed) parts.Add("pushed");
        var line = $"Synced {project} at {r.State.When.LocalDateTime:HH:mm}: {string.Join(", ", parts)}.";
        if (r.Renumbered.Count > 0) line += " " + Renumbered(r.Renumbered);
        if (!r.Pushed && r.Note.Length > 0) line += " " + r.Note;
        return line;
    }

    /// <summary>What a round renumbered (MER-0007), as a sentence for the status line: "WOR-0200 renumbered to WOR-0202: the
    /// other machine has a WOR-0200."; "" for none.</summary>
    public static string Renumbered(IReadOnlyList<CardRenumbered> renumbered) =>
        string.Concat(renumbered.Select(r => r.Text + ". ")).TrimEnd();

    static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}
