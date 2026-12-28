using Darg.Core;

namespace Darg.Desktop.ViewModels;

public partial class MainViewModel
{
    PushClient? _push;

    public string? PushProblem { get; private set; }

    public string? PushLast { get; private set; }

    public PushConfig? PushConfig => _push?.Config;

    public event Action? PushChanged;

    public void StartPush(PushConfig? config)
    {
        _push?.Dispose();
        _push = null;
        PushProblem = null;
        if (config is { On: true })
        {
            _push = new PushClient(config, new PushStore(Files, instanceFolder: Services.InstanceFolder), RealNtfy(), TimeProvider.System);
            _push.Answered += a => Ui.Post(() => FromPhone(a));
            _push.Problem += why => Ui.Post(() => { PushProblem = why; PushChanged?.Invoke(); });
            _push.Listen();
        }
        PushChanged?.Invoke();
    }

    static INtfyTransport RealNtfy() => new Darg.Core.Remote.Adapters.HttpNtfyTransport();

    public string? SavePush(PushConfig? config)
    {
        try
        {
            NtfySettings.Save(Files, config, instanceFolder: Services.InstanceFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Couldn't save synced/ntfy.json: {e.Message}"; }
        StartPush(config);
        return null;
    }

    void PushTell(string title, string what, string detail)
    {
        if (_push is not { } push) return;
        var ask = what == "has a question" || what.StartsWith("wants to use ", StringComparison.Ordinal);
        var failed = what.Contains("error", StringComparison.OrdinalIgnoreCase);
        _ = push.Send(PushStore.PlainMessage(push.Config, title, detail, urgent: ask || failed, tag: ask ? "question" : failed ? "x" : "white_check_mark"));
    }

    void PushDecision(ProjectViewModel project, string card, string title, CardDecision decision)
    {
        if (_push is { } push) _ = push.SendDecision(project.Config.Id, project.Name, card, title, decision);
    }

    void PushSettled(ProjectViewModel project, string card)
    {
        if (_push is { } push) _ = push.Settled(project.Config.Id, card);
    }

    void PushRenumbered(ProjectViewModel project, CardRenumbered r)
    {
        var store = _push?.Store ?? (Files.Exists(Path.Combine(InstanceConfig.Folder(Services.Environment, Services.Files), "push.json")) ? new PushStore(Files, instanceFolder: Services.InstanceFolder) : null);
        store?.Renumber(project.Config.Id, r.From, r.To);
    }

    void FromPhone(PushAnswer a)
    {
        var project = Projects.FirstOrDefault(p => string.Equals(p.Config.Id, a.Project, StringComparison.OrdinalIgnoreCase));
        string? error = project?.Board is not { } board ? $"{a.Project} isn't open here, so {a.Card} wasn't answered."
            : board.Show(a.Card) is null ? $"No card {a.Card} on {project.Name}'s boards any more."
            : board.Decide(a.Card, a.Label, "");
        var at = Services.Clock.GetLocalNow();
        PushLast = error is null ? $"{at:HH:mm} {a.Card}: you picked {a.Label} on the phone" : $"{at:HH:mm} {a.Card}: {error}";
        PushChanged?.Invoke();
        if (error is not null && _push is { } push)
            _ = push.Send(PushStore.PlainMessage(push.Config, $"Couldn't answer {a.Card}", error, urgent: true, tag: "warning"));
    }

    string PushApi(ApiArgs a)
    {
        if (a.Get("off") is "true") return SavePush(null) ?? "Phone notifications are off.";
        if (a.Get("topic") is { } topic)
        {
            var config = new PushConfig
            {
                Topic = topic.Trim() is "new" or "" ? PushConfig.NewTopic() : topic.Trim(),
                Server = a.Get("server") ?? _push?.Config.Server ?? PushConfig.DefaultServer,
                Token = a.Get("token") ?? _push?.Config.Token,
            };
            if (SavePush(config) is { } why) throw new ApiError(why);
        }
        return PushStatus();
    }

    public string PushStatus()
    {
        if (_push is not { } push) return "Phone notifications are off. Turn them on with {topic: \"new\"}.";
        var lines = new List<string>
        {
            $"On: subscribe to topic {push.Config.Topic} on {push.Config.Base} in the ntfy app.",
            $"Answers come back on {push.Config.ReplyTopic}; {push.Store.Pending.Count} decision(s) on the phone waiting.",
        };
        if (PushLast is { } last) lines.Add("Last answer: " + last);
        if (PushProblem is { } problem) lines.Add("Problem: " + problem);
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> PushTest()
    {
        if (_push is not { } push) return "Phone notifications are off.";
        return await push.Send(PushStore.PlainMessage(push.Config, "Darg: test", "Phone notifications from Darg reach this phone.", urgent: false, tag: "tada"))
            ?? $"Sent a test to {push.Config.Topic}.";
    }
}
