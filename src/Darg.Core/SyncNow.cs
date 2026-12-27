namespace Darg.Core.Sync;

public sealed record SyncNowPlan(string? Repo, bool Ready, bool FirstSync, string Text)
{
    public bool CanRun => Ready || FirstSync;
}

public static class SyncNow
{
    public static SyncNowPlan Plan(IFileStore files, string instanceFolder, IHubCli hub, ProjectConfig p)
    {
        if (ProjectData.RepoOf(p.Id, instanceFolder) is not { } repo)
            return new(null, false, false, $"{p.Name} has no git repo on this machine, so its .darg has no branch to sync.");
        if (DargBranch.IsAttached(files, repo)) return new(repo, true, false, "");
        if (DargBranch.TrackedBy(repo) is { } tracked) return new(repo, false, false, tracked);
        return new(repo, false, true, Confirm(files, instanceFolder, hub, p, repo));
    }

    static string Confirm(IFileStore fileStore, string instanceFolder, IHubCli hub, ProjectConfig p, string repo)
    {
        var folder = Path.Combine(repo, ProjectData.FolderName);
        var files = fileStore.Files(folder, "*", recursive: true).Count;
        var lines = new List<string>
        {
            $"First sync for {p.Name}: it puts .darg ({Count(files, "file")}) on its own {DargBranch.Branch} branch in {Path.GetFileName(repo)}.",
        };
        foreach (var (what, from) in DargBranch.VaultPlan(fileStore, instanceFolder, p.Id))
            lines.Add($"It moves the {what} in from {DargBranch.ShortPath(from)}, keeping the old folder as {Path.GetFileName(from)}{DargBranch.MovedMark}.");
        var target = DargRemote.Preview(repo, p.GitHub, hub);
        if (target.Remote is not { } remote) lines.Add($"It pushes nothing: {target.Note}");
        else if (target.Note.Length > 0) lines.Add($"It {Lower(target.Note).TrimEnd('.')} and pushes the branch there.");
        else lines.Add($"It pushes the branch to {RepoName(repo, remote)}.");
        lines.Add($"{p.Name} closes and opens again for the move.");
        return string.Join("\n", lines);
    }

    static string RepoName(string repo, string remote)
    {
        var url = CardTravel.Git(repo, "config", "--get", $"remote.{remote}.url").Output.Trim();
        if (url.Length == 0 && remote == DargRemote.Name
            && DargRemote.UrlFor(CardTravel.Git(repo, "config", "--get", "remote.origin.url").Output.Trim()) is { } made)
            url = made;
        return GitHub.ParseRemote(url) is { } gh ? $"{gh.Owner}/{gh.Name}" : remote;
    }

    static string Lower(string sentence) => sentence.Length > 0 ? char.ToLowerInvariant(sentence[0]) + sentence[1..] : sentence;

    public static string Round(IFileStore files, IHubCli hub, ProjectConfig p, string repo, MachineMark machine) =>
        Line(p.Name, DargSync.Round(files, hub, repo, machine, p.GitHub));

    public static (DargAttach Attach, string Line) First(IFileStore files, IHubCli hub, string instanceFolder, string? home, ProjectConfig p, string repo, MachineMark machine)
    {
        var target = DargRemote.For(repo, p.GitHub, hub);
        var attach = DargBranch.AttachProject(files, instanceFolder, p.Id, home, target.Remote, machine);
        if (!attach.Ok) return (attach, $"{p.Name}'s first sync stopped: {attach.Message}");
        var round = DargSync.Round(files, hub, repo, machine, p.GitHub);
        return (attach, $"{attach.Message} {Line(p.Name, round)}");
    }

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

    public static string Renumbered(IReadOnlyList<CardRenumbered> renumbered) =>
        string.Concat(renumbered.Select(r => r.Text + ". ")).TrimEnd();

    static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}
